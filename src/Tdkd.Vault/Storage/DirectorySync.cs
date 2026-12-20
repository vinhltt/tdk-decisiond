using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Tdkd.Vault.Storage;

/// <summary>Makes a renamed file survive a power loss. The runtime can flush files but not directories.</summary>
internal static partial class DirectorySync
{
    private const int CloseOnExecLinux = 0x80000; // O_CLOEXEC
    private const int CloseOnExecMac = 0x1000000;

    // The same numbers on Linux and macOS.
    private const int ReadOnly = 0; // O_RDONLY
    private const int Interrupted = 4; // EINTR
    private const int InvalidArgument = 22; // EINVAL

    /// <summary>Does nothing on Windows, where NTFS records a replaced file in its journal.</summary>
    /// <exception cref="IOException">The directory cannot be flushed.</exception>
    public static void Flush(string directory)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        // Another thread may start a program right now, which would inherit the descriptor otherwise.
        var flags = ReadOnly | (OperatingSystem.IsMacOS() ? CloseOnExecMac : CloseOnExecLinux);
        var descriptor = Retry(() => open(directory, flags), out var openError);
        if (descriptor < 0)
        {
            throw Failure(openError);
        }

        using var handle = new SafeFileHandle(descriptor, ownsHandle: true);

        // Some file systems cannot flush a directory and say so with this error; there is nothing more to do on them.
        if (Retry(() => fsync(handle), out var flushError) < 0 && flushError != InvalidArgument)
        {
            throw Failure(flushError);
        }
    }

    private static int Retry(Func<int> call, out int error)
    {
        int result;
        do
        {
            result = call();
            error = result < 0 ? Marshal.GetLastPInvokeError() : 0;
        }
        while (error == Interrupted);

        return result;
    }

    private static IOException Failure(int error) => new(
        $"The directory of the vault cannot be flushed: {Marshal.GetPInvokeErrorMessage(error)}", new Win32Exception(error));

    // open is variadic in C. Without O_CREAT only the fixed parameters are used, so the plain signature is correct.
    [LibraryImport("libc", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int open(string path, int flags);

    [LibraryImport("libc", SetLastError = true)]
    private static partial int fsync(SafeFileHandle file);
}
