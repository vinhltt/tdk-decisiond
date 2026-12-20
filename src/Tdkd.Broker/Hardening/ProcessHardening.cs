using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Tdkd.Broker.Hardening.MacOS;
using Tdkd.Broker.Hardening.Windows;
using Tdkd.Contracts;

namespace Tdkd.Broker.Hardening;

/// <summary>Protects the process before any command runs.</summary>
/// <remarks>
/// On Linux and macOS the protection itself happens earlier, in a constructor that is linked into the released program; see
/// <c>Native/early-hardening.h</c>. On Windows the process starts itself again in a protected one; see
/// <see cref="WindowsLauncher"/>. This class checks that the protection took effect and stops the process when it did not. The
/// only way to build a broker without these checks is the SecurityControl configuration, which exists as the negative control
/// of the security tests; nothing at run time turns them off.
/// </remarks>
internal static partial class ProcessHardening
{
    /// <summary>First call in <c>Main</c>, before arguments are parsed and before any secret can exist.</summary>
    /// <returns>
    /// Null when the command can run. Otherwise the exit code of this process: <see cref="ExitCodes.UnsafeEnvironment"/> when
    /// it is not protected, or on Windows the result of the protected process that ran the command.
    /// </returns>
    public static int? ApplyAtStartup(IReadOnlyList<string> arguments)
    {
        if (OperatingSystem.IsWindows())
        {
            return WindowsStartup.Run(arguments);
        }

#if !SECURITY_CONTROL
        try
        {
            Check(ReadState());
        }
        catch (UnsafeEnvironmentException exception)
        {
            Console.Error.WriteLine($"tdkd-broker: {exception.Message}");
            return ExitCodes.UnsafeEnvironment;
        }
#endif
        return null;
    }

    /// <summary>Compares the state of the process with what the broker needs before it may hold a key.</summary>
    /// <exception cref="UnsafeEnvironmentException">A protection is missing. The message never holds a variable's value.</exception>
    public static void Check(ProcessState state)
    {
        if (!state.Early.HasFlag(EarlyProtection.ProcessProtected) || !state.HasKernelProtection || state.CoreLimit != 0)
        {
            throw new UnsafeEnvironmentException(
                "The process could not be protected against memory reads and core dumps, so it will not hold keys. "
                + "Use the released program.");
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
    /// <remarks>
    /// Every program on the computer can read the command line of a running broker. So this also refuses to go on when a key
    /// seems to stand where the name of a variable belongs.
    /// </remarks>
    /// <exception cref="UnsafeEnvironmentException">
    /// A variable is present that neither the allowlist nor an option names, or an option does not name a variable.
    /// </exception>
    public static void CheckKeyVariables(IReadOnlyCollection<string> variableNames, IReadOnlyList<string> keyVariables)
    {
#if !SECURITY_CONTROL
        if (keyVariables.Any(given => !EnvironmentPolicy.IsName(given)
            || (!EnvironmentPolicy.IsUsualName(given) && !IsSet(given, variableNames))))
        {
            throw new UnsafeEnvironmentException(EnvironmentPolicy.PastedKeyAdvice);
        }

        if (keyVariables.Any(EnvironmentPolicy.IsRefusedKeyVariable))
        {
            throw new UnsafeEnvironmentException(
                "--key-env names a variable no key may come from; loader, runtime, TLS and proxy settings are refused");
        }

        var unexpected = OperatingSystem.IsWindows()
            ? WindowsEnvironment.UnexpectedNames(variableNames, keyVariables)
            : EnvironmentPolicy.UnexpectedNames(variableNames, keyVariables);
        if (unexpected.Count > 0)
        {
            throw new UnsafeEnvironmentException(
                $"{unexpected.Count} environment variables are set that no --key-env option names");
        }
#endif
    }

    /// <summary>True when a variable named with <c>--key-env</c> has arrived, even if it is empty.</summary>
    /// <param name="variableNames">The variables of the process. The constructor has taken those with a key out of them.</param>
    public static bool IsSet(string keyVariable, IReadOnlyCollection<string> variableNames) =>
        variableNames.Contains(keyVariable, StringComparer.Ordinal)
        || (!OperatingSystem.IsWindows() && EnvironBlock.IsSet(keyVariable));

    /// <summary>Names of the variables the process has now.</summary>
    public static IReadOnlyCollection<string> CurrentVariableNames() =>
        [.. Environment.GetEnvironmentVariables().Keys.Cast<string>()];

#if !SECURITY_CONTROL
    [UnsupportedOSPlatform("windows")]
    private static ProcessState ReadState()
    {
        var early = ReadEarlyProtection();
        return new ProcessState(
            early,
            HasKernelProtection,
            UnixProcess.CoreLimit,
            CurrentVariableNames(),
            [.. Environment.GetCommandLineArgs().Skip(1)]);
    }

#if TDKD_NATIVE_HARDENING
    [UnsupportedOSPlatform("windows")]
    private static bool HasKernelProtection =>
        OperatingSystem.IsMacOS() ? MacProcess.HasStrictSignature : OperatingSystem.IsLinux() && LinuxProcess.Dumpable == 0;

    private static EarlyProtection ReadEarlyProtection() => (EarlyProtection)tdkd_early_status();

    [DllImport("tdkd-early")]
    private static extern int tdkd_early_status();
#elif DEBUG
    /// <summary>
    /// A development build has no constructor, because only a released program links one. It protects itself here, which
    /// is later than a release does, so that the commands can be run and tested from a build tree. Variables of the
    /// development tools are dropped; whatever they changed in the runtime has already happened.
    /// </summary>
    [UnsupportedOSPlatform("windows")]
    private static EarlyProtection ReadEarlyProtection()
    {
        var isProtected = OperatingSystem.IsLinux() ? LinuxProcess.Protect() : UnixProcess.DisableCoreDumps();
        var early = isProtected ? EarlyProtection.ProcessProtected : EarlyProtection.None;
        var keyVariables = EnvironmentPolicy.KeyVariablesNamedBy([.. Environment.GetCommandLineArgs().Skip(1)]);
        foreach (var name in EnvironmentPolicy.UnexpectedNames(CurrentVariableNames(), keyVariables))
        {
            Environment.SetEnvironmentVariable(name, null);
        }

        return early | EarlyProtection.EnvironmentSanitized;
    }

    /// <summary>On macOS only the signature of a released program gives any.</summary>
    [UnsupportedOSPlatform("windows")]
    private static bool HasKernelProtection => !OperatingSystem.IsLinux() || LinuxProcess.Dumpable == 0;
#else
    // A release build without the constructor has no startup protection, and it says so by refusing.
    private static bool HasKernelProtection => false;

    private static EarlyProtection ReadEarlyProtection() => EarlyProtection.None;
#endif
#endif
}
