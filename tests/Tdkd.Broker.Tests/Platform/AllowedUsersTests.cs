using System.Text;
using Tdkd.Broker.Platform;

namespace Tdkd.Broker.Tests.Platform;

public class AllowedUsersTests
{
    [Fact]
    public void The_written_list_reads_back_as_the_ids()
    {
        var text = Encoding.UTF8.GetString(AllowedUsers.Format([(1000, "sample"), (1001, "sample-other")]));

        Assert.Equal([1000u, 1001u], AllowedUsers.Parse(text).Order());
        Assert.Contains("1000 # sample\n", text);
    }

    [Theory]
    [InlineData("")]
    [InlineData("# nobody\n\n")]
    public void A_list_without_an_entry_admits_nobody(string text) => Assert.Empty(AllowedUsers.Parse(text));

    [Theory]
    [InlineData("sample")]
    [InlineData("-1")]
    [InlineData("1000 1001")]
    [InlineData("1000,1001")]
    [InlineData("4294967296")]
    [InlineData("1000\n10x1")]
    public void A_line_that_is_no_user_id_makes_the_whole_list_invalid(string text) =>
        Assert.Throws<FormatException>(() => AllowedUsers.Parse(text));
}
