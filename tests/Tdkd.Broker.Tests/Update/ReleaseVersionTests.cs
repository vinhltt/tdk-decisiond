using Tdkd.Broker.Update;

namespace Tdkd.Broker.Tests.Update;

public class ReleaseVersionTests
{
    [Theory]
    [InlineData("1.0.0")]
    [InlineData("0.10.200")]
    public void Three_plain_numbers_are_a_version(string text) =>
        Assert.Equal(text, ReleaseVersion.Parse(text)?.ToString());

    [Theory]
    [InlineData("")]
    [InlineData("1.0")]
    [InlineData("1.0.0.0")]
    [InlineData("v1.0.0")]
    [InlineData("01.0.0")]
    [InlineData("1.0.0-beta")]
    [InlineData(" 1.0.0")]
    [InlineData("1.0.0\n")]
    [InlineData("1.+0.0")]
    [InlineData("1.0.-1")]
    [InlineData("1.0.99999999999")]
    [InlineData("../1.0.0")]
    [InlineData("\u0661.0.0")]
    public void Anything_else_is_not(string text) => Assert.Null(ReleaseVersion.Parse(text));

    [Theory]
    [InlineData("1.0.1", "1.0.0", true)]
    [InlineData("1.10.0", "1.9.0", true)]
    [InlineData("1.0.0", "1.0.0", false)]
    [InlineData("1.0.0", "1.0.1", false)]
    [InlineData("1.0.0-dev", "1.0.0", false)]
    [InlineData("1.0.1-dev", "1.0.0", true)]
    [InlineData("0.0.0-dev", "1.0.0", false)]
    public void An_installed_program_is_compared_by_its_numbers(string installed, string release, bool expected) =>
        Assert.Equal(expected, ReleaseVersion.IsNewer(installed, Version.Parse(release)));
}
