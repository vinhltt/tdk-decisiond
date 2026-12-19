using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Tdkd.Broker.Update;

/// <summary>
/// Who can write according to the extended POSIX ACL of a Linux file. With such an ACL the group bits of the mode are only the
/// mask, so the mode alone cannot say whether another account may write.
/// </summary>
/// <param name="GroupOwner">The group of the file may write.</param>
/// <param name="Users">Users named in the ACL who may write.</param>
/// <param name="Groups">Groups named in the ACL that may write.</param>
internal sealed record AclWriters(bool GroupOwner, IReadOnlyList<uint> Users, IReadOnlyList<uint> Groups);

internal static partial class PosixAcl
{
    private const string Attribute = "system.posix_acl_access";
    private const int NoAttribute = 61; // ENODATA: no ACL beyond the mode
    private const int NotSupported = 95; // ENOTSUP: the file system keeps no ACL
    private const int Version = 2;
    private const int HeaderSize = 4;
    private const int EntrySize = 8;
    private const ushort UserEntry = 0x02;
    private const ushort GroupOwnerEntry = 0x04;
    private const ushort GroupEntry = 0x08;
    private const ushort MaskEntry = 0x10;
    private const ushort Write = 0x02;

    // Far above the 25 entries that ext4 stores in an inode, and the 8 KiB of other file systems.
    private const int MaxBytes = 16384;

    /// <summary>Returns the stored ACL, or null when the file has none.</summary>
    /// <exception cref="IOException">The ACL exists but cannot be read.</exception>
    public static byte[]? Read(string path)
    {
        if (!OperatingSystem.IsLinux())
        {
            return null;
        }

        var buffer = new byte[MaxBytes];
        var length = getxattr(path, Attribute, ref buffer[0], (nuint)buffer.Length);
        if (length >= 0)
        {
            return buffer[..(int)length];
        }

        var error = Marshal.GetLastPInvokeError();
        return error is NoAttribute or NotSupported
            ? null
            : throw new IOException($"{path}: {Marshal.GetPInvokeErrorMessage(error)}");
    }

    /// <summary>Reads the entries that can give write access: the effective right is the right of the entry and the mask.</summary>
    /// <exception cref="FormatException">The bytes are no ACL of version 2.</exception>
    public static AclWriters Parse(ReadOnlySpan<byte> acl)
    {
        if (acl.Length < HeaderSize || (acl.Length - HeaderSize) % EntrySize != 0
            || BinaryPrimitives.ReadUInt32LittleEndian(acl) != Version)
        {
            throw new FormatException("The ACL is not one that this program knows");
        }

        var entries = new List<(ushort Tag, ushort Permissions, uint Id)>();
        for (var offset = HeaderSize; offset < acl.Length; offset += EntrySize)
        {
            entries.Add((
                BinaryPrimitives.ReadUInt16LittleEndian(acl[offset..]),
                BinaryPrimitives.ReadUInt16LittleEndian(acl[(offset + 2)..]),
                BinaryPrimitives.ReadUInt32LittleEndian(acl[(offset + 4)..])));
        }

        // Without a mask entry every entry counts as it is.
        var maskAllows = entries.Where(entry => entry.Tag == MaskEntry).All(entry => (entry.Permissions & Write) != 0);
        bool Writes((ushort Tag, ushort Permissions, uint Id) entry) => (entry.Permissions & Write) != 0 && maskAllows;

        return new AclWriters(
            entries.Any(entry => entry.Tag == GroupOwnerEntry && Writes(entry)),
            [.. entries.Where(entry => entry.Tag == UserEntry && Writes(entry)).Select(entry => entry.Id)],
            [.. entries.Where(entry => entry.Tag == GroupEntry && Writes(entry)).Select(entry => entry.Id)]);
    }

    [LibraryImport("libc", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    [SupportedOSPlatform("linux")]
    private static partial nint getxattr(string path, string name, ref byte value, nuint size);
}
