using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Tdkd.Broker.Daemon;

/// <summary>
/// Locks a directory against other programs that ask in the same way. The system gives the lock back when its holder ends,
/// however that happens, and there is no file that could be left behind.
/// </summary>
[UnsupportedOSPlatform("windows")]
internal static partial class DirectoryLock
{
    // The same numbers on Linux and macOS.
    private const int ReadOnly = 0; // O_RDONLY
    private const int ExclusiveWithoutWaiting = 2 | 4; // LOCK_EX, LOCK_NB
    private const int Interrupted = 4; // EINTR

    private static readonly int CloseOnExec = OperatingSystem.IsMacOS() ? 0x1000000 : 0x80000; // O_CLOEXEC
    private static readonly int WouldBlock = OperatingSystem.IsMacOS() ? 35 : 11; // EWOULDBLOCK

    /// <returns>The lock, which disposing gives back, or null while another program has it.</returns>
    /// <exception cref="IOException">The directory cannot be opened.</exception>
    public static IDisposable? TryTake(string directory)
    {
        var descriptor = open(directory, ReadOnly | CloseOnExec);
        if (descriptor < 0)
        {
            var error = Marshal.GetLastPInvokeError();
            throw new IOException($"{directory}: {Marshal.GetPInvokeErrorMessage(error)}", new Win32Exception(error));
        }

        var handle = new SafeFileHandle(descriptor, ownsHandle: true);
        int result;
        do
        {
            result = flock(handle, ExclusiveWithoutWaiting);
        }
        while (result < 0 && Marshal.GetLastPInvokeError() == Interrupted);

        // Some network file systems have no such lock. A broker there still notices by itself that it was replaced.
        if (result < 0 && Marshal.GetLastPInvokeError() == WouldBlock)
        {
            handle.Dispose();
            return null;
        }

        return handle;
    }

    // open is variadic in C. Without O_CREAT only the fixed parameters are used, so the plain signature is correct.
    [LibraryImport("libc", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int open(string path, int flags);

    [LibraryImport("libc", SetLastError = true)]
    private static partial int flock(SafeFileHandle file, int operation);
}
