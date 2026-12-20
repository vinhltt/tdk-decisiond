using System.Buffers.Binary;
using System.Runtime.Versioning;
using Tdkd.Broker.Update;
using Tdkd.TestSupport;

namespace Tdkd.Broker.Tests.Update;

/// <summary>
/// The cases of tests/shared/write-access-cases.tsv, which the test of the install script judges as well. Both must give the
/// same answer for a folder, its owner, its group, its mode and its access entries, with the same accounts and groups.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class WriteAccessTableTests
{
    private const ushort UserOwner = 0x01;
    private const ushort User = 0x02;
    private const ushort GroupOwner = 0x04;
    private const ushort Group = 0x08;
    private const ushort Mask = 0x10;
    private const ushort Other = 0x20;

    public WriteAccessTableTests() => Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix modes and access lists do not exist on Windows");

    public static TheoryData<string> Cases => [.. Rows().Select(row => row[0])];

    [Theory]
    [MemberData(nameof(Cases))]
    public void Each_case_of_the_table_is_judged_as_the_table_says(string id)
    {
        var row = Rows().Single(candidate => candidate[0] == id);
        var user = uint.Parse(row[1].Split(':')[0]);
        var mode = (UnixFileMode)Convert.ToInt32(row[6], 8);
        var acl = row[7] == "-" ? null : BuildAcl(row[7], ref mode);
        var file = new UnixFile(uint.Parse(row[4]), uint.Parse(row[5]), mode);

        var refused = WriteAccess.OthersCanWrite(file, user, Lines(row[2]), Lines(row[3]), acl);

        Assert.Equal(row[8] == "refuse", refused);
    }

    private static string[][] Rows() => [.. File.ReadAllLines(RepositoryRoot.PathOf("tests", "shared", "write-access-cases.tsv"))
        .Where(line => line.Length > 0 && line[0] != '#')
        .Select(line => line.Split('\t'))];

    private static string[] Lines(string field) =>
        field is "-" or "UNREADABLE" ? [] : field.Split(';', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>
    /// The list as the kernel stores it. With a list the group bits that stat shows are the mask, so the mode is changed that way.
    /// </summary>
    private static byte[] BuildAcl(string entries, ref UnixFileMode mode)
    {
        var bits = (int)mode;
        var list = new List<(ushort Tag, ushort Permissions, uint Id)>
        {
            (UserOwner, (ushort)((bits >> 6) & 7), 0),
            (GroupOwner, (ushort)((bits >> 3) & 7), 0),
            (Other, (ushort)(bits & 7), 0),
        };
        ushort? mask = null;
        foreach (var entry in entries.Split(','))
        {
            var parts = entry.Split(':');
            var permissions = (ushort)((parts[2].Contains('r') ? 4 : 0) | (parts[2].Contains('w') ? 2 : 0) | (parts[2].Contains('x') ? 1 : 0));
            switch (parts[0])
            {
                case "u":
                    list.Add((User, permissions, uint.Parse(parts[1])));
                    break;
                case "g":
                    list.Add((Group, permissions, uint.Parse(parts[1])));
                    break;
                default:
                    mask = permissions;
                    list.Add((Mask, permissions, 0));
                    break;
            }
        }

        Assert.NotNull(mask);
        mode = (UnixFileMode)((bits & ~0x38) | (mask.Value << 3));
        var bytes = new byte[4 + 8 * list.Count];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, 2);
        for (var index = 0; index < list.Count; index++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(4 + 8 * index), list[index].Tag);
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(6 + 8 * index), list[index].Permissions);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8 + 8 * index), list[index].Id);
        }

        return bytes;
    }
}
