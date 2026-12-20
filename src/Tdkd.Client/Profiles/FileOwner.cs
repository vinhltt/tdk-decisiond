using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Tdkd.Client.Platform;

namespace Tdkd.Client.Profiles;

/// <summary>Tells who owns a file or folder, which the runtime cannot.</summary>
internal static partial class FileOwner
{
    private const uint Root = 0;

    private const int CurrentDirectory = -100; // AT_FDCWD
    private const int DoNotFollowLinks = 0x100; // AT_SYMLINK_NOFOLLOW
    private const uint OwnerOnly = 0x8; // STATX_UID

    // struct statx is 256 bytes on every Linux architecture; struct stat is 144 bytes on both macOS architectures.
    private const int BufferSize = 256;
    private const int OwnerOffset = 20;
    private const int OwnerOffsetOnMac = 16;

    /// <summary>
    /// Returns false when the owner is another account than this user and root, or when it cannot be told. A link counts as
    /// itself, so nobody can pass off a link of their own as the file it points to. Always true on Windows, which has no such
    /// numbers.
    /// </summary>
    public static bool IsThisUserOrRoot(string path) =>
        OperatingSystem.IsWindows() || (Find(path) is { } owner && (owner == Root || owner == LibC.UserId));

    /// <summary>Returns the user id of the owner, or null when the path cannot be examined.</summary>
    [UnsupportedOSPlatform("windows")]
    public static uint? Find(string path)
    {
        var buffer = new byte[BufferSize];
        var (result, offset) = OperatingSystem.IsMacOS()
            ? (ReadOnMac(path, ref buffer[0]), OwnerOffsetOnMac)
            : (statx(CurrentDirectory, path, DoNotFollowLinks, OwnerOnly, ref buffer[0]), OwnerOffset);
        return result == 0 ? BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(offset)) : null;
    }

    // On x64 the plain name is the old call with 32-bit inode numbers and another layout.
    private static int ReadOnMac(string path, ref byte buffer) =>
        RuntimeInformation.ProcessArchitecture == Architecture.X64 ? lstat64(path, ref buffer) : lstat(path, ref buffer);

    [LibraryImport("libc", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int statx(int directory, string path, int flags, uint mask, ref byte buffer);

    // Not named libc, because the static Linux program binds everything named so when it is linked.
    [LibraryImport("libSystem.dylib", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int lstat(string path, ref byte buffer);

    [LibraryImport("libSystem.dylib", EntryPoint = "lstat$INODE64", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int lstat64(string path, ref byte buffer);
}
