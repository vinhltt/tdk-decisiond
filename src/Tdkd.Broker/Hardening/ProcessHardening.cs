using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Tdkd.Contracts;

namespace Tdkd.Broker.Hardening;

/// <summary>Protects the process before any command runs.</summary>
/// <remarks>
/// On Linux the protection itself happens earlier, in the constructor of <c>Native/early-hardening.c</c>, which is linked
/// into the static program. This class checks that it took effect and stops the process when it did not. The only way to
/// build a broker without these checks is the SecurityControl configuration, which exists as the negative control of the
/// security tests; nothing at run time turns them off.
/// </remarks>
internal static partial class ProcessHardening
{
    /// <summary>
    /// First call in <c>Main</c>, before arguments are parsed and before any secret can exist. Ends the process with
    /// <see cref="ExitCodes.UnsafeEnvironment"/> when the process is not protected.
    /// </summary>
    public static void ApplyAtStartup()
    {
#if !SECURITY_CONTROL
        // Windows and macOS get their own protection; this build has none for them yet.
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        try
        {
            Check(ReadState());
        }
        catch (UnsafeEnvironmentException exception)
        {
            Console.Error.WriteLine($"tdkd-broker: {exception.Message}");
            Environment.Exit(ExitCodes.UnsafeEnvironment);
        }
#endif
    }

    /// <summary>Compares the state of the process with what the broker needs before it may hold a key.</summary>
    /// <exception cref="UnsafeEnvironmentException">A protection is missing. The message never holds a variable's value.</exception>
    public static void Check(ProcessState state)
    {
        if (!state.Early.HasFlag(EarlyProtection.ProcessProtected) || state.Dumpable != 0 || state.CoreLimit != 0)
        {
            throw new UnsafeEnvironmentException(
                "The process could not be protected against memory reads and core dumps, so it will not hold keys. "
                + "On Linux, use the released static program.");
        }

        var keyVariables = EnvironmentPolicy.KeyVariablesNamedBy(state.Arguments);
        if (keyVariables.Any(EnvironmentPolicy.IsRefusedKeyVariable))
        {
            throw new UnsafeEnvironmentException(
                "--key-env names a variable no key may come from; loader, runtime, TLS and proxy settings are refused");
        }

        var unexpected = EnvironmentPolicy.UnexpectedNames(state.VariableNames, keyVariables);
        if (!state.Early.HasFlag(EarlyProtection.EnvironmentSanitized) || unexpected.Count > 0)
        {
            throw new UnsafeEnvironmentException(
                $"The environment was not cleaned before the program started ({unexpected.Count} unexpected variables), "
                + "so settings in it may already have taken effect");
        }
    }

    /// <summary>
    /// Checks the environment again against the options the command line parser found. The constructor reads the command
    /// line by its own rules; if the two ever disagree, a variable would stay that no option asked for.
    /// </summary>
    /// <exception cref="UnsafeEnvironmentException">A variable is present that neither the allowlist nor an option names.</exception>
    public static void CheckKeyVariables(IReadOnlyCollection<string> variableNames, IReadOnlyList<string> keyVariables)
    {
#if !SECURITY_CONTROL
        if (keyVariables.Any(EnvironmentPolicy.IsRefusedKeyVariable))
        {
            throw new UnsafeEnvironmentException(
                "--key-env names a variable no key may come from; loader, runtime, TLS and proxy settings are refused");
        }

        var unexpected = EnvironmentPolicy.UnexpectedNames(variableNames, keyVariables);
        if (unexpected.Count > 0)
        {
            throw new UnsafeEnvironmentException(
                $"{unexpected.Count} environment variables are set that no --key-env option names");
        }
#endif
    }

    /// <summary>Names of the variables the process has now.</summary>
    public static IReadOnlyCollection<string> CurrentVariableNames() =>
        [.. Environment.GetEnvironmentVariables().Keys.Cast<string>()];

#if !SECURITY_CONTROL
    [SupportedOSPlatform("linux")]
    private static ProcessState ReadState()
    {
        var early = ReadEarlyProtection();
        return new ProcessState(
            early,
            LinuxProcess.Dumpable,
            LinuxProcess.CoreLimit,
            CurrentVariableNames(),
            [.. Environment.GetCommandLineArgs().Skip(1)]);
    }

#if TDKD_NATIVE_HARDENING
    private static EarlyProtection ReadEarlyProtection() => (EarlyProtection)tdkd_early_status();

    [DllImport("tdkd-early")]
    private static extern int tdkd_early_status();
#elif DEBUG
    /// <summary>
    /// A development build has no constructor, because only the static program links one. It protects itself here, which
    /// is later than a release does, so that the commands can be run and tested from a build tree. Variables of the
    /// development tools are dropped; whatever they changed in the runtime has already happened.
    /// </summary>
    [SupportedOSPlatform("linux")]
    private static EarlyProtection ReadEarlyProtection()
    {
        var early = LinuxProcess.Protect() ? EarlyProtection.ProcessProtected : EarlyProtection.None;
        var keyVariables = EnvironmentPolicy.KeyVariablesNamedBy([.. Environment.GetCommandLineArgs().Skip(1)]);
        foreach (var name in EnvironmentPolicy.UnexpectedNames(CurrentVariableNames(), keyVariables))
        {
            Environment.SetEnvironmentVariable(name, null);
        }

        return early | EarlyProtection.EnvironmentSanitized;
    }
#else
    // A release build that was not linked as the static program has no startup protection, and it says so by refusing.
    private static EarlyProtection ReadEarlyProtection() => EarlyProtection.None;
#endif
#endif
}
