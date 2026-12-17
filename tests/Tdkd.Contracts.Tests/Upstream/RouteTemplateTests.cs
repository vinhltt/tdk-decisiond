using Tdkd.Contracts.Upstream;

namespace Tdkd.Contracts.Tests.Upstream;

public class RouteTemplateTests
{
    private static readonly RouteTemplate WithAccount = new("POST", "/accounts/{account_id}/run/sample", "sample");

    [Fact]
    public void A_plain_route_resolves_to_itself()
    {
        var route = new RouteTemplate("POST", "/v1/decisions");

        Assert.False(route.NeedsAccountId);
        Assert.Equal("/v1/decisions", route.ResolvePath(null));
    }

    [Fact]
    public void An_account_route_resolves_to_one_fixed_path()
    {
        Assert.True(WithAccount.NeedsAccountId);
        Assert.Equal("/accounts/0123abcd/run/sample", WithAccount.ResolvePath("0123abcd"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("..")]
    [InlineData("a/b")]
    [InlineData("a%2Fb")]
    [InlineData("a?b")]
    [InlineData("{account_id}")]
    [InlineData("a b")]
    public void An_account_id_that_could_change_the_path_is_refused(string? accountId)
    {
        Assert.Throws<ArgumentException>(() => WithAccount.ResolvePath(accountId));
    }

    [Fact]
    public void An_overlong_account_id_is_refused()
    {
        Assert.False(RouteTemplate.IsValidAccountId(new string('a', 65)));
    }
}
