using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Tdkd.TestSupport.Helper;

/// <summary>Moves this process into a new session, which has no controlling terminal, and runs a command there.</summary>
internal static partial class SessionLauncher
{
    public static int Run(string fileName, string[] arguments)
    {
        if (OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Starting a process without a console is not implemented for Windows yet");
        }

        // Fails for a process group leader. A process that .NET or a script starts is never one.
        if (setsid() < 0)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }

        using var process = Process.Start(new ProcessStartInfo(fileName, arguments) { UseShellExecute = false })!;
        process.WaitForExit();
        return process.ExitCode;
    }

    [LibraryImport("libc", SetLastError = true)]
    private static partial int setsid();
}
