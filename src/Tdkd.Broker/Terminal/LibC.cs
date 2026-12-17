using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Tdkd.Broker.Terminal;

/// <summary>The few C library calls the terminal needs, for Linux (x64, arm64) and macOS (x64, arm64).</summary>
internal static partial class LibC
{
    private const int Interrupted = 4; // EINTR on both systems

    private const int ReadWrite = 2; // O_RDWR
    private const int NoControllingTerminalLinux = 0x100; // O_NOCTTY
    private const int NoControllingTerminalMac = 0x20000;
    private const int CloseOnExecLinux = 0x80000; // O_CLOEXEC
    private const int CloseOnExecMac = 0x1000000;

    private const int AfterFlush = 2; // TCSAFLUSH: wait for output, then drop unread input

    // struct termios is 60 bytes with 32-bit flags on Linux and 72 bytes with 64-bit flags on macOS. c_lflag is the fourth
    // flag field on both, and both are little-endian, so the low 32 bits of it are at four times the flag size minus one.
    private const int AttributesBufferSize = 128;
    private const int LocalFlagsOffsetLinux = 3 * sizeof(uint);
    private const int LocalFlagsOffsetMac = 3 * sizeof(ulong);

    private const uint Echo = 0x8; // ECHO on both systems
    private const uint EchoNewLineLinux = 0x40; // ECHONL
    private const uint EchoNewLineMac = 0x10;

    /// <summary>Opens a terminal device. The handle is invalid when there is none.</summary>
    public static SafeFileHandle OpenTerminal(string path)
    {
        var flags = OperatingSystem.IsMacOS()
            ? ReadWrite | NoControllingTerminalMac | CloseOnExecMac
            : ReadWrite | NoControllingTerminalLinux | CloseOnExecLinux;
        while (true)
        {
            var descriptor = open(path, flags);
            if (descriptor >= 0 || Marshal.GetLastPInvokeError() != Interrupted)
            {
                return new SafeFileHandle(descriptor, ownsHandle: true);
            }
        }
    }

    /// <summary>Returns the number of bytes read; zero means the end of the input.</summary>
    public static int Read(SafeFileHandle device, Span<byte> buffer)
    {
        while (true)
        {
            var count = read(device, ref MemoryMarshal.GetReference(buffer), (nuint)buffer.Length);
            if (count >= 0)
            {
                return (int)count;
            }

            ThrowUnlessInterrupted();
        }
    }

    public static int Write(SafeFileHandle device, ReadOnlySpan<byte> bytes)
    {
        while (true)
        {
            var count = write(device, ref MemoryMarshal.GetReference(bytes), (nuint)bytes.Length);
            if (count >= 0)
            {
                return (int)count;
            }

            ThrowUnlessInterrupted();
        }
    }

    /// <summary>Returns the terminal settings as the raw bytes of <c>struct termios</c>.</summary>
    public static byte[] GetAttributes(SafeFileHandle device)
    {
        var attributes = new byte[AttributesBufferSize];
        while (tcgetattr(device, ref attributes[0]) != 0)
        {
            ThrowUnlessInterrupted();
        }

        return attributes;
    }

    public static void SetAttributes(SafeFileHandle device, byte[] attributes)
    {
        while (tcsetattr(device, AfterFlush, ref attributes[0]) != 0)
        {
            ThrowUnlessInterrupted();
        }
    }

    /// <summary>Returns a copy of the settings that hides typed characters but still shows the line end.</summary>
    public static byte[] WithoutEcho(byte[] attributes)
    {
        var (offset, echoNewLine) = OperatingSystem.IsMacOS()
            ? (LocalFlagsOffsetMac, EchoNewLineMac)
            : (LocalFlagsOffsetLinux, EchoNewLineLinux);
        var changed = (byte[])attributes.Clone();
        var flags = BinaryPrimitives.ReadUInt32LittleEndian(changed.AsSpan(offset));
        BinaryPrimitives.WriteUInt32LittleEndian(changed.AsSpan(offset), (flags & ~Echo) | echoNewLine);
        return changed;
    }

    private static void ThrowUnlessInterrupted()
    {
        var error = Marshal.GetLastPInvokeError();
        if (error != Interrupted)
        {
            throw new IOException($"The terminal failed: {Marshal.GetPInvokeErrorMessage(error)}", new Win32Exception(error));
        }
    }

    // open is variadic in C. Without O_CREAT only the fixed parameters are used, so the plain signature is correct.
    [LibraryImport("libc", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int open(string path, int flags);

    [LibraryImport("libc", SetLastError = true)]
    private static partial nint read(SafeFileHandle device, ref byte buffer, nuint count);

    [LibraryImport("libc", SetLastError = true)]
    private static partial nint write(SafeFileHandle device, ref byte buffer, nuint count);

    [LibraryImport("libc", SetLastError = true)]
    private static partial int tcgetattr(SafeFileHandle device, ref byte attributes);

    [LibraryImport("libc", SetLastError = true)]
    private static partial int tcsetattr(SafeFileHandle device, int when, ref byte attributes);
}
