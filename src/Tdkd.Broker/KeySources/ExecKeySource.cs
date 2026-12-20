using System.Runtime.Versioning;
using System.Text;
using Tdkd.Broker.Hardening;
using Tdkd.Broker.KeySources.Helper;
using Tdkd.Contracts.Protocol;
using Tdkd.Vault;
using Tdkd.Vault.Payload;

namespace Tdkd.Broker.KeySources;

/// <summary>
/// Runs a helper program, such as the command line client of a secret manager, and reads the key from its standard output.
/// </summary>
/// <remarks>
/// <para>
/// The vault fixes the program, its content, its arguments and the names of the variables it gets. It runs without a shell,
/// without a terminal, and with nothing in its environment but those variables.
/// </para>
/// <para>
/// Their values cannot come from the vault, and the broker drops almost its whole environment when it starts. So a helper
/// can be given what the broker keeps anyway (see <see cref="EnvironmentPolicy.AllowedNames"/>) and what the user names with
/// <c>--key-env</c> for this unlock. No other variable gets past the start of the broker for a helper's sake.
/// </para>
/// <para>
/// The helper itself is an ordinary process: while it runs, another process of the same user can read its memory, its
/// environment and what it prints, and can run the same helper on its own. The broker cannot change that.
/// </para>
/// </remarks>
internal sealed class ExecKeySource(KeySourceOptions options, TimeSpan timeout) : IKeySource
{
    /// <summary>
    /// Long enough for a request over the network, and shorter than the 45 seconds for which the kernel holds up someone who
    /// wants to write to the helper (see <see cref="VerifiedProgram"/>).
    /// </summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);

    public ExecKeySource(KeySourceOptions options)
        : this(options, DefaultTimeout)
    {
    }

    public KeySourceKind Kind => KeySourceKind.Exec;

    public byte[] Resolve(VaultBinding binding)
    {
        if (binding.Key is not HelperKey helper)
        {
            throw new KeySourceException($"The vault names no helper program for {binding.Name}");
        }

        if (!OperatingSystem.IsLinux())
        {
            throw new KeySourceException(
                $"{binding.Name}: keys from helper programs are not supported on this system. Replace it with "
                + "'tdkd-broker key add'.");
        }

        try
        {
            return Run(helper);
        }
        catch (HelperException exception)
        {
            throw new KeySourceException($"The helper program of {binding.Name} {exception.Message}", exception);
        }
    }

    [SupportedOSPlatform("linux")]
    private byte[] Run(HelperKey helper)
    {
        using var program = VerifiedProgram.Open(helper.FileName, helper.Sha256);
        using var arguments = new NativeTextArray(
            [.. helper.Arguments.Prepend(helper.FileName).Select(argument => Encoding.UTF8.GetBytes(argument))]);
        using var environment = CreateEnvironment(helper.PassedVariables);
        return HelperProcess.ReadKey(program, arguments, environment, timeout);
    }

    [SupportedOSPlatform("linux")]
    private NativeTextArray CreateEnvironment(IReadOnlyList<string> names)
    {
        var entries = new List<byte[]>();
        try
        {
            foreach (var name in names.Distinct(StringComparer.Ordinal))
            {
                entries.Add(CreateVariable(name));
            }

            return new NativeTextArray(entries);
        }
        finally
        {
            entries.ForEach(SecretBytes.Zero);
        }
    }

    /// <summary>Returns <c>NAME=value</c>. The value may be a secret, such as the access token of a secret manager.</summary>
    [SupportedOSPlatform("linux")]
    private byte[] CreateVariable(string name)
    {
        if (!EnvironmentPolicy.AllowedNames.Contains(name, StringComparer.Ordinal)
            && !options.AllowedVariables.Contains(name, StringComparer.Ordinal))
        {
            throw new HelperException(VariableName.MayBeShown(name)
                ? $"needs {VariableName.Describe(name)}, which no --key-env option names. Set the variable and add the option "
                    + "to unlock this profile."
                : $"needs {VariableName.Describe(name)}. {VariableName.AdviceOnHidden}");
        }

        var value = EnvironBlock.Read(name)
            ?? throw new HelperException($"needs {VariableName.Describe(name)}, which is not set");
        try
        {
            var prefix = Encoding.UTF8.GetBytes(name + "=");
            var entry = SecretBytes.Allocate(prefix.Length + value.Length);
            prefix.CopyTo(entry, 0);
            value.CopyTo(entry, prefix.Length);
            return entry;
        }
        finally
        {
            SecretBytes.Zero(value);
        }
    }
}
