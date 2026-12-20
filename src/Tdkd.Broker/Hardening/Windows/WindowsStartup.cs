using System.ComponentModel;
using System.Runtime.Versioning;
using Tdkd.Broker.Platform.Windows;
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
            // The service manager of Windows talks to the process that it started, so there can be no launcher in between. The
            // account of the service keeps other programs out instead; see ProtectServiceProcess.
            if (WindowsServiceHost.IsStartedBy(arguments))
            {
                return null;
            }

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

    /// <summary>
    /// What the process of the service can still do for itself. Its account already keeps every user out who is no
    /// administrator. This adds an obstacle for administrators, who then have to ask Windows for the right to debug others.
    /// </summary>
    /// <remarks>
    /// The environment stays as it is. Only an administrator can set the variables that a service gets, and whoever is one can
    /// replace the program as well.
    /// </remarks>
    /// <exception cref="UnsafeEnvironmentException">A protection did not take effect.</exception>
    public static void ProtectServiceProcess()
    {
#if !SECURITY_CONTROL
        const int extensionPointPolicy = 6; // ProcessExtensionPointDisablePolicy
        const uint noExtensionPoints = 1;
        try
        {
            AccessList.Apply(SystemCalls.GetCurrentProcess(), AccessList.ForProcess);
            SystemCalls.Require(SystemCalls.SetProcessMitigationPolicy(
                WindowsProcessState.ImageLoadPolicy, WindowsProcessState.LocalAndSystemFirst, sizeof(uint)));
            SystemCalls.Require(SystemCalls.SetProcessMitigationPolicy(extensionPointPolicy, noExtensionPoints, sizeof(uint)));
            if (WindowsProcessState.Read() is not { IsClosed: true, PrefersSystemLibraries: true })
            {
                throw new UnsafeEnvironmentException("The process of the service is not protected, so it will not hold keys.");
            }
        }
        catch (Win32Exception exception)
        {
            throw new UnsafeEnvironmentException(
                $"The process of the service could not be protected, so it will not hold keys: {exception.Message}");
        }
#endif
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
