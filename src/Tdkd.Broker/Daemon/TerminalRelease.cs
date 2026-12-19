#if TDKD_NATIVE_HARDENING
using System.Globalization;
#endif
using System.Runtime.InteropServices;
#if !TDKD_NATIVE_HARDENING
using Tdkd.Broker.Hardening.Windows;
#endif

namespace Tdkd.Broker.Daemon;

/// <summary>
/// Lets go of the terminal once the daemon serves requests. In the released programs for Linux and macOS, a small launcher
/// process stands between the shell and the daemon (see <c>Hardening/Native/early-hardening.h</c>); it ends as soon as it is
/// told that the daemon is ready, and the shell prompt comes back. On Windows, <see cref="WindowsLauncher"/> has that place.
/// A program without a launcher stays in the foreground.
/// </summary>
internal static partial class TerminalRelease
{
#if TDKD_NATIVE_HARDENING
    private const int ReadWrite = 2; // O_RDWR
    private const int CloseOnExec = 0x80000; // O_CLOEXEC
    private const string DescriptorDirectory = "/proc/self/fd";

    /// <summary>
    /// Leaves the terminal's session, points the standard streams at nothing, and only then tells the launcher. In that
    /// order, because the launcher's exit may close the terminal, and that must not reach the daemon as a hang-up.
    /// </summary>
    public static void Detach()
    {
        if (OperatingSystem.IsMacOS())
        {
            // The same steps in C, because what they need from that system is a set of C structures.
            tdkd_release_terminal();
            return;
        }

        var launcher = tdkd_launcher_descriptor();
        if (launcher < 0)
        {
            return;
        }

        // Cannot fail in a way that matters: the daemon is a child of the launcher, so it leads no process group.
        _ = setsid();

        var nothing = open("/dev/null", ReadWrite);
        if (nothing >= 0)
        {
            foreach (var descriptor in FindStandardStreams())
            {
                _ = dup3(nothing, descriptor, descriptor > 2 ? CloseOnExec : 0);
            }

            if (nothing > 2)
            {
                _ = close(nothing);
            }
        }

        byte ready = 1;
        _ = write(launcher, ref ready, 1);
        _ = close(launcher);
    }

    /// <summary>
    /// Returns the standard streams and every other descriptor of the same terminal, pipe or file. The console of the
    /// runtime writes through copies it made, and as long as one of them is open, a program that reads the output of unlock
    /// waits for its end.
    /// </summary>
    private static IReadOnlyList<int> FindStandardStreams()
    {
        int[] standard = [0, 1, 2];
        try
        {
            var targets = standard.Select(TargetOf).OfType<string>().ToHashSet(StringComparer.Ordinal);
            return
            [
                .. Directory.EnumerateFileSystemEntries(DescriptorDirectory)
                    .Select(entry => int.Parse(Path.GetFileName(entry), CultureInfo.InvariantCulture))
                    .Where(descriptor => descriptor <= 2 || (TargetOf(descriptor) is { } target && targets.Contains(target)))
                    .Union(standard),
            ];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return standard;
        }
    }

    private static string? TargetOf(int descriptor) =>
        new FileInfo(Path.Combine(DescriptorDirectory, descriptor.ToString(CultureInfo.InvariantCulture))).LinkTarget;

    // Each of these two exists in the program for one system only. The compiler knows the system, so the call to the other one
    // is not in the program.
    [DllImport("tdkd-early")]
    private static extern int tdkd_launcher_descriptor();

    [DllImport("tdkd-early")]
    private static extern void tdkd_release_terminal();

    [LibraryImport("libc")]
    private static partial int setsid();

    // open is variadic in C. Without O_CREAT only the fixed parameters are used, so the plain signature is correct.
    [LibraryImport("libc", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int open(string path, int flags);

    // Unlike dup2, it fails when both are the same descriptor, which then is already what it should be.
    [LibraryImport("libc")]
    private static partial int dup3(int from, int to, int flags);

    [LibraryImport("libc")]
    private static partial int close(int descriptor);

    [LibraryImport("libc")]
    private static partial nint write(int descriptor, ref byte buffer, nuint count);
#else
    public static void Detach()
    {
        if (OperatingSystem.IsWindows())
        {
            LaunchedProcess.LeaveTerminal();
        }
    }
#endif
}
