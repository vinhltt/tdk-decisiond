using System.Runtime.InteropServices;

namespace Tdkd.Broker.Daemon;

/// <summary>
/// Lets go of the terminal once the daemon serves requests. In the static Linux program, a small launcher process stands
/// between the shell and the daemon (see <c>Hardening/Native/early-hardening.c</c>); it ends as soon as it is told that
/// the daemon is ready, and the shell prompt comes back. A program without that launcher stays in the foreground.
/// </summary>
internal static partial class TerminalRelease
{
#if TDKD_NATIVE_HARDENING
    private const int ReadWrite = 2; // O_RDWR

    /// <summary>
    /// Leaves the terminal's session, points the standard streams at nothing, and only then tells the launcher. In that
    /// order, because the launcher's exit may close the terminal, and that must not reach the daemon as a hang-up.
    /// </summary>
    public static void Detach()
    {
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
            for (var standard = 0; standard <= 2; standard++)
            {
                _ = dup2(nothing, standard);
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

    [DllImport("tdkd-early")]
    private static extern int tdkd_launcher_descriptor();

    [LibraryImport("libc")]
    private static partial int setsid();

    // open is variadic in C. Without O_CREAT only the fixed parameters are used, so the plain signature is correct.
    [LibraryImport("libc", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int open(string path, int flags);

    [LibraryImport("libc")]
    private static partial int dup2(int from, int to);

    [LibraryImport("libc")]
    private static partial int close(int descriptor);

    [LibraryImport("libc")]
    private static partial nint write(int descriptor, ref byte buffer, nuint count);
#else
    public static void Detach()
    {
    }
#endif
}
