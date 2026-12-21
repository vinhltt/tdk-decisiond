using System.Text;
using Tdkd.Broker.Platform;
using Tdkd.TestSupport;

namespace Tdkd.Broker.Tests.Platform;

public class AllowedUsersTests
{
    [Fact]
    public void The_written_list_reads_back_as_the_accounts()
    {
        const string identifier = "S-1-5-21-1004336348-1177238915-682003330-1001";
        var text = Encoding.UTF8.GetString(AllowedUsers.Format([("1000", "sample"), (identifier, "sample-other")]));

        Assert.Equal(["1000", identifier], AllowedUsers.Parse(text).Order());
        Assert.Contains("1000 # sample\n", text);
    }

    [Theory]
    [InlineData("")]
    [InlineData("# nobody\n\n")]
    public void A_list_without_an_entry_admits_nobody(string text) => Assert.Empty(AllowedUsers.Parse(text));

    [Fact]
    public void A_list_that_cannot_be_read_is_not_taken_for_one_without_an_entry()
    {
        using var directory = new TemporaryDirectory();
        var list = directory.PathOf("allowed-users");
        Assert.Empty(AllowedUsers.Read(list, out var missing));
        Assert.Contains(list, missing);

        File.WriteAllText(list, "# nobody\n");
        Assert.Empty(AllowedUsers.Read(list, out var none));
        Assert.Null(none);

        File.WriteAllText(list, "1001\n1000 # sample\n");
        Assert.Equal(["1000", "1001"], AllowedUsers.Read(list, out var problem));
        Assert.Null(problem);

        File.WriteAllText(list, "1000\nsample\n");
        Assert.Empty(AllowedUsers.Read(list, out var damaged));
        Assert.Contains($"{list} is damaged", damaged);

        if (!OperatingSystem.IsWindows() && !Environment.IsPrivilegedProcess)
        {
            File.SetUnixFileMode(list, UnixFileMode.None);
            Assert.Empty(AllowedUsers.Read(list, out var closed));
            Assert.Contains(list, closed);
        }
    }

    [Theory]
    [InlineData("sample")]
    [InlineData("-1")]
    [InlineData("1000 1001")]
    [InlineData("1000,1001")]
    [InlineData("4294967296")]
    [InlineData("1000\n10x1")]
    [InlineData("01000")]
    [InlineData("S-1-5")]
    [InlineData("S-1-5-21-")]
    [InlineData("S-1-5-21-x")]
    [InlineData("s-1-5-21-1001")]
    public void A_line_that_is_no_account_makes_the_whole_list_invalid(string text) =>
        Assert.Throws<FormatException>(() => AllowedUsers.Parse(text));
}
