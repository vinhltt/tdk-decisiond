using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Tdkd.Broker.Daemon;

/// <summary>
/// A file that only grows, even when two processes write to it at once. On Linux and macOS the kernel puts every write at
/// the end of the file; a stream that merely starts at the end would let two brokers overwrite each other's lines while
/// one takes over from the other.
/// </summary>
internal sealed partial class AppendOnlyFile : IDisposable
{
    private const int Interrupted = 4; // EINTR on both systems

    private const int WriteOnly = 1; // O_WRONLY on both systems
    private const int LinuxFlags = WriteOnly | 0x400 | 0x80000; // O_APPEND, O_CLOEXEC
    private const int MacFlags = WriteOnly | 0x8 | 0x1000000;

    private readonly SafeFileHandle? _descriptor;
    private readonly FileStream? _stream;

    private AppendOnlyFile(SafeFileHandle? descriptor, FileStream? stream)
    {
        _descriptor = descriptor;
        _stream = stream;
    }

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
                return new AppendOnlyFile(null, new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite));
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

        return new AppendOnlyFile(new SafeFileHandle(descriptor, ownsHandle: true), null);
    }

    /// <summary>Adds the bytes at the end of the file, whatever another writer did in the meantime.</summary>
    /// <exception cref="IOException">The bytes could not be written completely.</exception>
    public void Append(ReadOnlySpan<byte> bytes)
    {
        if (_stream is not null)
        {
            _stream.Seek(0, SeekOrigin.End);
            _stream.Write(bytes);
            _stream.Flush();
            return;
        }

        while (bytes.Length > 0)
        {
            var count = write(_descriptor!, ref MemoryMarshal.GetReference(bytes), (nuint)bytes.Length);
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

    public void Dispose()
    {
        _descriptor?.Dispose();
        _stream?.Dispose();
    }

    // open is variadic in C. Without O_CREAT only the fixed parameters are used, so the plain signature is correct.
    [LibraryImport("libc", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int open(string path, int flags);

    [LibraryImport("libc", SetLastError = true)]
    private static partial nint write(SafeFileHandle descriptor, ref byte buffer, nuint count);
}
