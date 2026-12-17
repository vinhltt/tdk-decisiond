using Tdkd.Contracts.Configuration;

namespace Tdkd.Contracts.Tests.Configuration;

public class EntryNameTests
{
    [Theory]
    [InlineData("sample")]
    [InlineData("sample-dev")]
    [InlineData("2nd_sample.v1")]
    public void Plain_names_are_valid(string name) => Assert.True(EntryName.IsValid(name));

    [Theory]
    [InlineData("")]
    [InlineData("--sample")]
    [InlineData(".sample")]
    [InlineData("sample dev")]
    [InlineData("sample/dev")]
    [InlineData("sample\r\nX-Sample: 1")]
    [InlineData("sämple")]
    public void Names_that_could_be_read_as_something_else_are_refused(string name) => Assert.False(EntryName.IsValid(name));

    [Fact]
    public void Length_is_limited()
    {
        Assert.True(EntryName.IsValid(new string('a', 64)));
        Assert.False(EntryName.IsValid(new string('a', 65)));
    }
}
