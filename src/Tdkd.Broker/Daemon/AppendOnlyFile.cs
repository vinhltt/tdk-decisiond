using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Tdkd.Broker.Daemon;

/// <summary>
/// A file that only grows, even when two processes write to it at once. The system puts every write at the end of the file;
/// a stream that merely starts at the end would let two brokers overwrite each other's lines while one takes over from the
/// other.
/// </summary>
internal sealed partial class AppendOnlyFile : IDisposable
{
    private const int Interrupted = 4; // EINTR on both systems

    private const int WriteOnly = 1; // O_WRONLY on both systems
    private const int LinuxFlags = WriteOnly | 0x400 | 0x80000; // O_APPEND, O_CLOEXEC
    private const int MacFlags = WriteOnly | 0x8 | 0x1000000;

    private readonly SafeFileHandle _descriptor;

    private AppendOnlyFile(SafeFileHandle descriptor) => _descriptor = descriptor;

    /// <summary>Opens or creates the file, readable and writable by its owner only.</summary>
    /// <exception cref="IOException">The file cannot be opened, or its name is a link.</exception>
    public static AppendOnlyFile Open(string path)
    {
        // A link would send the lines into whatever file its owner picked.
        if (new FileInfo(path).LinkTarget is not null)
        {
            throw new IOException($"{path} is a link and is not written to");
        }

        try
        {
            if (OperatingSystem.IsWindows())
            {
                return new AppendOnlyFile(OpenOnWindows(path));
            }

            // Created here, with its mode, so that the C call below needs no third argument.
            new FileStream(path, new FileStreamOptions
            {
                Mode = FileMode.OpenOrCreate,
                Access = FileAccess.Write,
                Share = FileShare.ReadWrite,
                UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
            }).Dispose();
        }
        catch (UnauthorizedAccessException exception)
        {
            throw new IOException($"{path} cannot be opened", exception);
        }

        var descriptor = open(path, OperatingSystem.IsMacOS() ? MacFlags : LinuxFlags);
        if (descriptor < 0)
        {
            throw new IOException($"{path} cannot be opened", new Win32Exception(Marshal.GetLastPInvokeError()));
        }

        return new AppendOnlyFile(new SafeFileHandle(descriptor, ownsHandle: true));
    }

    /// <summary>Adds the bytes at the end of the file, whatever another writer did in the meantime.</summary>
    /// <exception cref="IOException">The bytes could not be written completely.</exception>
    public void Append(ReadOnlySpan<byte> bytes)
    {
        if (OperatingSystem.IsWindows())
        {
            // The offset has no meaning for a handle that can only append.
            RandomAccess.Write(_descriptor, bytes, fileOffset: 0);
            return;
        }

        while (bytes.Length > 0)
        {
            var count = write(_descriptor, ref MemoryMarshal.GetReference(bytes), (nuint)bytes.Length);
            if (count > 0)
            {
                bytes = bytes[(int)count..];
            }
            else if (Marshal.GetLastPInvokeError() != Interrupted)
            {
                throw new IOException("The file could not be written", new Win32Exception(Marshal.GetLastPInvokeError()));
            }
        }
    }

    public void Dispose() => _descriptor.Dispose();

    /// <summary>
    /// The right to append without the right to write is what makes Windows put every write at the end. A stream of .NET asks
    /// for both, also when it is opened for appending.
    /// </summary>
    private static SafeFileHandle OpenOnWindows(string path)
    {
        const uint appendOnly = 0x100004; // FILE_APPEND_DATA, SYNCHRONIZE
        const uint shareReadAndWrite = 3;
        const uint openOrCreate = 4; // OPEN_ALWAYS
        const uint ordinaryFile = 0x80; // FILE_ATTRIBUTE_NORMAL
        var handle = CreateFileW(Path.GetFullPath(path), appendOnly, shareReadAndWrite, 0, openOrCreate, ordinaryFile, 0);
        if (handle.IsInvalid)
        {
            var failure = new Win32Exception(Marshal.GetLastPInvokeError());
            handle.Dispose();
            throw new IOException($"{path} cannot be opened", failure);
        }

        return handle;
    }

    // open is variadic in C. Without O_CREAT only the fixed parameters are used, so the plain signature is correct.
    [LibraryImport("libc", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int open(string path, int flags);

    [LibraryImport("libc", SetLastError = true)]
    private static partial nint write(SafeFileHandle descriptor, ref byte buffer, nuint count);

    [LibraryImport("kernel32", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFileW(
        string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);
}
