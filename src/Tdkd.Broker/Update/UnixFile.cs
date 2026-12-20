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
    private const int DoNotFollow = 0x100; // AT_SYMLINK_NOFOLLOW

    // STATX_TYPE, STATX_MODE, STATX_NLINK, STATX_UID, STATX_GID, STATX_INO
    private const uint Wanted = 0x1 | 0x2 | 0x4 | 0x8 | 0x10 | 0x100;
    private const int PermissionBits = 0xFFF;
    private const int KindBits = 0xF000;
    private const int LinkKind = 0xA000;
    private const int DirectoryKind = 0x4000;
    private const int NoSuchEntry = 2; // ENOENT
    private const int NotADirectory = 20; // ENOTDIR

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
            throw Failure(path, Marshal.GetLastPInvokeError());
        }

        return new UnixFile(
            BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(owner)),
            BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(group)),
            (UnixFileMode)(BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(mode)) & PermissionBits));
    }

    /// <summary>Examines what is at a path itself: a link there is not followed. Returns null when there is nothing.</summary>
    /// <exception cref="IOException">The path cannot be examined.</exception>
    public static UnixEntry? FindEntry(string path)
    {
        var buffer = new byte[BufferSize];
        if (!TryExamine(path, buffer, follow: false))
        {
            var error = Marshal.GetLastPInvokeError();
            return error is NoSuchEntry or NotADirectory ? null : throw Failure(path, error);
        }

        var (owner, mode) = OperatingSystem.IsMacOS() ? (16, 4) : (20, 28);
        var kind = BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(mode)) & KindBits;
        return new UnixEntry(
            BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(owner)),
            OperatingSystem.IsMacOS()
                ? BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(6))
                : BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(16)),
            IsLink: kind == LinkKind,
            IsDirectory: kind == DirectoryKind);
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

    private static IOException Failure(string path, int error) =>
        new($"{path}: {Marshal.GetPInvokeErrorMessage(error)}", new Win32Exception(error));

    private static bool TryExamine(string path, byte[] buffer, bool follow = true) => 0 == (OperatingSystem.IsMacOS()
        ? ReadMac(path, ref buffer[0], follow)
        : statx(CurrentDirectory, path, follow ? 0 : DoNotFollow, Wanted, ref buffer[0]));

    // On x64 the plain names are the old calls with 32-bit inode numbers and another layout.
    private static int ReadMac(string path, ref byte buffer, bool follow) =>
        (RuntimeInformation.ProcessArchitecture == Architecture.X64, follow) switch
        {
            (true, true) => stat64(path, ref buffer),
            (true, false) => lstat64(path, ref buffer),
            (false, true) => stat(path, ref buffer),
            (false, false) => lstat(path, ref buffer),
        };

    [LibraryImport("libc")]
    private static partial uint geteuid();

    [LibraryImport("libc", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int statx(int directory, string path, int flags, uint mask, ref byte buffer);

    // Not named libc, because the static Linux program binds everything named so when it is linked.
    [LibraryImport("libSystem.dylib", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int stat(string path, ref byte buffer);

    [LibraryImport("libSystem.dylib", EntryPoint = "stat$INODE64", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int stat64(string path, ref byte buffer);

    [LibraryImport("libSystem.dylib", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int lstat(string path, ref byte buffer);

    [LibraryImport("libSystem.dylib", EntryPoint = "lstat$INODE64", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int lstat64(string path, ref byte buffer);
}

/// <summary>What is at a path itself, which may be a link.</summary>
/// <param name="Names">How many names the file has. With more than one, it is also somewhere else.</param>
internal sealed record UnixEntry(uint Owner, uint Names, bool IsLink, bool IsDirectory);
