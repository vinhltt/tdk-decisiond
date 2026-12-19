using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Tdkd.Broker.Update;

/// <summary>Owner, group and mode of a file or folder, after following links. The runtime can only tell the mode.</summary>
[UnsupportedOSPlatform("windows")]
internal sealed partial record UnixFile(uint Owner, uint Group, UnixFileMode Mode)
{
    private const int CurrentDirectory = -100; // AT_FDCWD
    private const uint Wanted = 0x2 | 0x8 | 0x10 | 0x100; // STATX_MODE, STATX_UID, STATX_GID, STATX_INO
    private const int PermissionBits = 0xFFF;

    // struct statx is 256 bytes on every Linux architecture; struct stat is 144 bytes on both macOS architectures.
    private const int BufferSize = 256;

    public static uint CurrentUser => geteuid();

    /// <exception cref="IOException">The file does not exist or cannot be examined.</exception>
    public static UnixFile Read(string path)
    {
        var buffer = new byte[BufferSize];
        var (owner, group, mode) = OperatingSystem.IsMacOS() ? (16, 20, 4) : (20, 24, 28);
        if (!TryExamine(path, buffer))
        {
            var error = Marshal.GetLastPInvokeError();
            throw new IOException($"{path}: {Marshal.GetPInvokeErrorMessage(error)}", new Win32Exception(error));
        }

        return new UnixFile(
            BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(owner)),
            BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(group)),
            (UnixFileMode)(BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(mode)) & PermissionBits));
    }

    /// <summary>
    /// Returns the numbers that tell the file at a path, after following links, from every other file. They are not given to
    /// another file while a program has this one open. Returns null when the path leads to nothing or cannot be followed.
    /// </summary>
    public static (ulong Device, ulong Inode)? IdentityOf(string path)
    {
        var buffer = new byte[BufferSize];
        if (!TryExamine(path, buffer))
        {
            return null;
        }

        return OperatingSystem.IsMacOS()
            ? (UInt32At(0), BinaryPrimitives.ReadUInt64LittleEndian(buffer.AsSpan(8)))
            : (((ulong)UInt32At(136) << 32) | UInt32At(140), BinaryPrimitives.ReadUInt64LittleEndian(buffer.AsSpan(32)));

        uint UInt32At(int offset) => BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(offset));
    }

    private static bool TryExamine(string path, byte[] buffer) => 0 == (OperatingSystem.IsMacOS()
        ? ReadMac(path, ref buffer[0])
        : statx(CurrentDirectory, path, 0, Wanted, ref buffer[0]));

    // On x64 the plain name is the old call with 32-bit inode numbers and another layout.
    private static int ReadMac(string path, ref byte buffer) =>
        RuntimeInformation.ProcessArchitecture == Architecture.X64 ? stat64(path, ref buffer) : stat(path, ref buffer);

    [LibraryImport("libc")]
    private static partial uint geteuid();

    [LibraryImport("libc", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int statx(int directory, string path, int flags, uint mask, ref byte buffer);

    // Not named libc, because the static Linux program binds everything named so when it is linked.
    [LibraryImport("libSystem.dylib", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int stat(string path, ref byte buffer);

    [LibraryImport("libSystem.dylib", EntryPoint = "stat$INODE64", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int stat64(string path, ref byte buffer);
}
