using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Tdkd.Contracts.Configuration;

/// <summary>
/// Finds the folder that Linux keeps for the sockets of a logged-in user without asking <c>XDG_RUNTIME_DIR</c>. Programs that
/// clean the environment, such as some secret managers, drop that variable. Without this, a broker that one of them started
/// would listen in a folder where the client does not look.
/// </summary>
[SupportedOSPlatform("linux")]
public static partial class SessionDirectory
{
    private const string Root = "/run/user";

    private const int CurrentDirectory = -100; // AT_FDCWD
    private const int DoNotFollowLinks = 0x100; // AT_SYMLINK_NOFOLLOW
    private const uint TypeModeAndOwner = 0x1 | 0x2 | 0x8; // STATX_TYPE, STATX_MODE, STATX_UID

    private const int TypeBits = 0xF000; // S_IFMT
    private const int DirectoryType = 0x4000; // S_IFDIR
    private const int GroupAndOtherBits = 0x3F;

    // struct statx has one layout on every architecture.
    private const int BufferSize = 256;
    private const int OwnerOffset = 20;
    private const int ModeOffset = 28;

    /// <summary>Returns null when the system has no such folder for this user, or when others could enter it.</summary>
    public static string? Find() => Find(Root, geteuid());

    /// <param name="root">Holds one folder for each user, named after the user id.</param>
    public static string? Find(string root, uint user)
    {
        var path = $"{root}/{user}";
        var buffer = new byte[BufferSize];
        if (statx(CurrentDirectory, path, DoNotFollowLinks, TypeModeAndOwner, ref buffer[0]) != 0)
        {
            return null;
        }

        var owner = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(OwnerOffset));
        var mode = BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(ModeOffset));
        var isPrivate = (mode & TypeBits) == DirectoryType && (mode & GroupAndOtherBits) == 0 && owner == user;
        return isPrivate ? path : null;
    }

    [LibraryImport("libc")]
    private static partial uint geteuid();

    [LibraryImport("libc", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int statx(int directory, string path, int flags, uint mask, ref byte buffer);
}
