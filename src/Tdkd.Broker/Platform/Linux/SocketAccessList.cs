using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Tdkd.Broker.Platform.Linux;

/// <summary>
/// Lets named users connect to a Unix socket. A user who is not named gets the same answer from the kernel as for any other
/// file they may not open, so their <c>tdkd</c> goes on to the broker they unlocked themselves.
/// </summary>
/// <remarks>
/// A group would do the same, but a new member has to sign in again before it counts. The format is the one of the
/// extended attribute: a version, then entries of a tag, permissions and an id, in the order of the tags.
/// </remarks>
[SupportedOSPlatform("linux")]
internal static partial class SocketAccessList
{
    private const string Attribute = "system.posix_acl_access";

    private const int HeaderSize = sizeof(uint);
    private const int EntrySize = 2 * sizeof(ushort) + sizeof(uint);
    private const uint Version = 2; // POSIX_ACL_XATTR_VERSION
    private const uint NoId = uint.MaxValue; // ACL_UNDEFINED_ID

    private const ushort Owner = 0x01; // ACL_USER_OBJ
    private const ushort NamedUser = 0x02; // ACL_USER
    private const ushort OwningGroup = 0x04; // ACL_GROUP_OBJ
    private const ushort Mask = 0x10; // ACL_MASK
    private const ushort Others = 0x20; // ACL_OTHER

    private const ushort None = 0;
    private const ushort ReadWrite = 6;

    /// <summary>Returns false when the file system has no access lists.</summary>
    public static bool TryAdmit(string socketPath, IEnumerable<uint> users)
    {
        var list = Encode(users);
        return setxattr(socketPath, Attribute, ref list[0], (nuint)list.Length, 0) == 0;
    }

    internal static byte[] Encode(IEnumerable<uint> users)
    {
        (ushort Tag, ushort Permissions, uint Id)[] entries =
        [
            (Owner, ReadWrite, NoId),
            .. users.Order().Select(user => (NamedUser, ReadWrite, user)),
            (OwningGroup, None, NoId),
            (Mask, ReadWrite, NoId),
            (Others, None, NoId),
        ];
        var list = new byte[HeaderSize + entries.Length * EntrySize];
        BinaryPrimitives.WriteUInt32LittleEndian(list, Version);
        var rest = list.AsSpan(HeaderSize);
        foreach (var (tag, permissions, id) in entries)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(rest, tag);
            BinaryPrimitives.WriteUInt16LittleEndian(rest[2..], permissions);
            BinaryPrimitives.WriteUInt32LittleEndian(rest[4..], id);
            rest = rest[EntrySize..];
        }

        return list;
    }

    [LibraryImport("libc", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int setxattr(string path, string name, ref byte value, nuint size, int flags);
}
