using System.Globalization;
using Tdkd.Broker.Platform.MacOS;
using Tdkd.TestSupport;

namespace Tdkd.Broker.Tests.Platform.MacOS;

/// <summary>
/// The entries of tests/shared/mac-access-list-cases.tsv, which the test of the install script judges as well, with the text
/// of the system as it is parsed here.
/// </summary>
public class MacAccessListTableTests
{
    private const uint User = 501;
    private const string Id = "ABCDEFAB-CDEF-ABCD-EFAB-CDEF0000000C";

    public static TheoryData<string> Cases => [.. Rows().Select(row => row[0])];

    [Theory]
    [MemberData(nameof(Cases))]
    public void Each_entry_of_the_table_is_judged_as_the_table_says(string id)
    {
        var row = Rows().Single(candidate => candidate[0] == id);
        var number = row[1] == "user" && row[2] == "me" ? User : uint.Parse(row[3], CultureInfo.InvariantCulture);
        var decision = row[5] == "-" ? row[4] : $"{row[4]},{row[5]}";
        var text = $"!#acl 1\n{row[1]}:{Id}:{row[2]}:{number}:{decision}:{row[6]}\n";

        Assert.Equal(row[7] == "true", MacAccessList.AllowsChangeBy(text, User));
        Assert.Equal(row[8] == "true", MacAccessList.AllowsAnythingTo(text, User));
    }

    private static string[][] Rows() => [.. File.ReadAllLines(RepositoryRoot.PathOf("tests", "shared", "mac-access-list-cases.tsv"))
        .Where(line => line.Length > 0 && line[0] != '#')
        .Select(line => line.Split('\t'))];
}
