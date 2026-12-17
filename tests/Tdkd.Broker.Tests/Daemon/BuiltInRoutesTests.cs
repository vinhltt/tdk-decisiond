using Tdkd.Broker.Daemon;
using Tdkd.Contracts.Upstream;

namespace Tdkd.Broker.Tests.Daemon;

public class BuiltInRoutesTests
{
    private const string SampleAccount = "0123456789abcdef0123456789abcdef";

    [Fact]
    public void Every_provider_name_has_one_row()
    {
        Assert.Equal(ProviderNames.All.Order(), BuiltInRoutes.Providers.Select(row => row.Name).Order());
        Assert.All(BuiltInRoutes.Providers, row => Assert.Same(row, BuiltInRoutes.Find(row.Name)));
        Assert.Null(BuiltInRoutes.Find("sample"));
    }

    [Fact]
    public void Every_route_goes_to_https_with_a_path_that_matches_literally()
    {
        Assert.All(BuiltInRoutes.Providers, row =>
        {
            Assert.Equal(Uri.UriSchemeHttps, row.Origin.Uri.Scheme);
            Assert.False(row.Origin.IsLoopback);
            Assert.NotEmpty(row.Routes);
            Assert.All(row.Routes, route =>
            {
                Assert.Contains(route.Method, new[] { "GET", "POST" });
                var path = route.ResolvePath(route.NeedsAccountId ? SampleAccount : null);
                Assert.Equal(path, new Uri(row.Origin.Uri, path).PathAndQuery);
            });
        });
    }

    [Theory]
    [InlineData("typesafe", "https://api.typesafe.ai", "Authorization", WireFormat.SystemOne, "/v1/systemone")]
    [InlineData("openrouter", "https://openrouter.ai", "Authorization", WireFormat.SystemOne, "/api/v1/decisions")]
    [InlineData("openai", "https://api.openai.com", "Authorization", WireFormat.OpenAiDecisions, "/v1/decisions")]
    [InlineData("gemini", "https://generativelanguage.googleapis.com", "x-goog-api-key", WireFormat.GeminiDecisions,
        "/v1beta/decisions")]
    [InlineData("vercel-ai-gateway", "https://ai-gateway.vercel.sh", "Authorization", WireFormat.OpenAiDecisions,
        "/v1/decisions")]
    public void A_key_is_bound_to_its_own_origin(
        string provider, string origin, string header, WireFormat format, string path)
    {
        var row = BuiltInRoutes.Find(provider)!;

        Assert.Equal((origin, header, format), (row.Origin.ToString(), row.Auth.Name, row.Format));
        Assert.Contains(new RouteTemplate("POST", path), row.Routes);
        Assert.All(row.Routes, route => Assert.False(route.NeedsAccountId));
    }

    [Fact]
    public void Cloudflare_has_one_route_that_names_the_account_and_the_model()
    {
        var row = BuiltInRoutes.Find("cloudflare")!;
        var route = Assert.Single(row.Routes);

        Assert.Equal("https://api.cloudflare.com", row.Origin.ToString());
        Assert.True(route.NeedsAccountId);
        Assert.Equal("@cf/cloudflare/clef-2", route.FixedModel);
        Assert.Equal(
            $"/client/v4/accounts/{SampleAccount}/ai/run/@cf/cloudflare/clef-2", route.ResolvePath(SampleAccount));
        Assert.Throws<ArgumentException>(() => route.ResolvePath(null));
    }

    [Fact]
    public void Only_openrouter_was_called_with_a_real_key()
    {
        Assert.Equal(
            ["openrouter"],
            BuiltInRoutes.Providers.Where(row => row.Check == RouteCheck.LiveCall).Select(row => row.Name));
    }
}
