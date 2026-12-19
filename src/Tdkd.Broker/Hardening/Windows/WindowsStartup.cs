using System.ComponentModel;
using System.Runtime.Versioning;
using Tdkd.Contracts;

namespace Tdkd.Broker.Hardening.Windows;

/// <summary>What happens in <c>Main</c> before any command runs: the process is launched again, or it checks itself.</summary>
[SupportedOSPlatform("windows")]
internal static class WindowsStartup
{
    /// <returns>The exit code when this process has nothing left to do, or null when it is the one that runs the command.</returns>
    public static int? Run(IReadOnlyList<string> arguments)
    {
        // It starts the programs that it downloaded, and it never opens the vault.
        var startsPrograms = arguments is ["update", ..];
        try
        {
#if !SECURITY_CONTROL
            WindowsLibraries.LoadOnlyFromSystemFolder();
            DisableCrashDumps();
#endif
            if (!LaunchedProcess.TryJoin())
            {
                return WindowsLauncher.Run(startsPrograms);
            }

#if !SECURITY_CONTROL
            WindowsProcessState.Read().Check(startsPrograms);
#endif
            return null;
        }
        catch (Exception exception) when (exception is UnsafeEnvironmentException or Win32Exception)
        {
            Console.Error.WriteLine(
                exception is Win32Exception
                    ? $"tdkd-broker: The process could not be protected, so it will not hold keys: {exception.Message}"
                    : $"tdkd-broker: {exception.Message}");
            return ExitCodes.UnsafeEnvironment;
        }
    }

#if !SECURITY_CONTROL
    /// <summary>
    /// Keeps Windows from writing the memory of a crashed broker into a file. The protected process inherits the mode, so it
    /// holds there from the first moment.
    /// </summary>
    private static void DisableCrashDumps()
    {
        const uint noDialogs = 0x1; // SEM_FAILCRITICALERRORS
        const uint noCrashReport = 0x2; // SEM_NOGPFAULTERRORBOX
        _ = SystemCalls.SetErrorMode(SystemCalls.GetErrorMode() | noDialogs | noCrashReport);
    }
#endif
}
