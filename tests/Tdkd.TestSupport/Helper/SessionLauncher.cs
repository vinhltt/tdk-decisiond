using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Tdkd.TestSupport.Windows;

namespace Tdkd.TestSupport.Helper;

/// <summary>
/// Runs a command without a terminal. On Linux and macOS this process moves into a new session, which has none; on Windows the
/// command gets a console that has no window, or no console.
/// </summary>
internal static partial class SessionLauncher
{
    public static int Run(string fileName, string[] arguments)
    {
        if (OperatingSystem.IsWindows())
        {
            return RunOnWindows(fileName, arguments, ConsoleKind.WithoutWindow);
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

    [SupportedOSPlatform("windows")]
    public static int RunOnWindows(string fileName, string[] arguments, ConsoleKind console)
    {
        const int input = -10, output = -11, error = -12;
        var streams = new StandardHandles(
            WindowsCalls.GetStdHandle(input), WindowsCalls.GetStdHandle(output), WindowsCalls.GetStdHandle(error));
        using var process = WindowsProcess.Start(fileName, arguments, streams, console);
        process.WaitForExitAsync(CancellationToken.None).GetAwaiter().GetResult();
        return process.ExitCode;
    }

    [LibraryImport("libc", SetLastError = true)]
    private static partial int setsid();
}
