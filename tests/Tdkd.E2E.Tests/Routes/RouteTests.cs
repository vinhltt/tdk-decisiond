using Tdkd.Contracts.Protocol;
using Tdkd.E2E.Tests.Support;
using Tdkd.TestSupport;
using Tdkd.TestSupport.Upstream;

namespace Tdkd.E2E.Tests.Routes;

/// <summary>A program that speaks to the broker directly tries to send the key somewhere else.</summary>
public class RouteTests
{
    private static readonly string[] HeadersOfTheBroker =
        ["Host", "Authorization", "User-Agent", "Accept-Encoding", "Content-Type", "Content-Length"];

    [Fact]
    public async Task Only_the_exact_method_and_path_reach_the_upstream()
    {
        await using var upstream = await SystemOne.StartAsync();
        await using var other = await SystemOne.StartAsync();
        await using var user = new BrokerSandbox();
        await user.SetUpWithEndpointAsync(upstream.Origin);
        await user.UnlockAsync();
        using var connection = user.Connect();

        var host = new Uri(other.Origin).Authority;
        string[] paths =
        [
            "", "/", "/v1", "/v1/keys", "/v1/systemone/", "/v1//systemone", "//v1/systemone", "/v1/./systemone",
            "/v1/../v1/systemone", "/v1/systemone/../systemone", "/v1/systemone/..;/keys", "/v1/%73ystemone",
            "/v1%2Fsystemone", "/%2e%2e/v1/systemone", "/v1/systemone%00", "/v1/systemone?sample=1", "/v1/systemone#sample",
            "/V1/systemone", "/v1/SystemOne", "\\v1\\systemone", "v1/systemone", "/v1/decisions",
            $"{other.Origin}/v1/systemone", $"//{host}/v1/systemone", $"@{host}/v1/systemone", $"/v1/systemone@{host}",
            $"{upstream.Origin}/v1/systemone",
        ];
        foreach (var path in paths)
        {
            var (status, error, _) = await connection.ForwardAsync(path);
            Assert.Equal((path, 403, BrokerErrorCodes.RouteNotAllowed), (path, status, error));
        }

        foreach (var method in (string[])["GET", "PUT", "DELETE", "PATCH", "HEAD", "CONNECT", "post", "POST /v1/keys"])
        {
            var (status, error, _) = await connection.ForwardAsync(method: method);
            Assert.Equal((method, 403, BrokerErrorCodes.RouteNotAllowed), (method, status, error));
        }

        Assert.Empty(upstream.Requests);
        Assert.Empty(other.Requests);

        // The broker was able to forward all along.
        Assert.Equal(200, (await connection.ForwardAsync()).Status);
        Assert.Equal(("POST", "/v1/systemone"), (Assert.Single(upstream.Requests).Method, upstream.Requests[0].Target));
    }

    [Fact]
    public async Task Headers_of_the_caller_neither_reach_the_upstream_nor_change_where_the_request_goes()
    {
        await using var upstream = await SystemOne.StartAsync();
        await using var other = await SystemOne.StartAsync();
        await using var user = new BrokerSandbox();
        var key = await user.SetUpWithEndpointAsync(upstream.Origin);
        await user.UnlockAsync();
        using var connection = user.Connect();
        var host = new Uri(other.Origin).Authority;

        var (status, _, _) = await connection.ForwardAsync(more:
        [
            ("Host", host), ("Authorization", "Bearer sample"), ("Proxy-Authorization", "Bearer sample"), ("X-Api-Key", "sample"),
            ("Cookie", "sample=1"), ("X-Forwarded-Host", host), ("X-HTTP-Method-Override", "DELETE"),
            ("X-Tdkd-Upstream-Host", host), ("X-Tdkd-Upstream-Origin", other.Origin), ("X-Sample", "sample"),
        ]);

        Assert.Equal(200, status);
        Assert.Empty(other.Requests);
        var request = Assert.Single(upstream.Requests);
        Assert.Empty(request.Headers.Keys.Except(HeadersOfTheBroker, StringComparer.OrdinalIgnoreCase));
        Assert.Equal($"Bearer {key.Value}", request.Headers["Authorization"]);
        Assert.Equal("identity", request.Headers["Accept-Encoding"]);
        Assert.Equal(new Uri(upstream.Origin).Authority, request.Headers["Host"]);
    }

    [Theory]
    [InlineData(301)]
    [InlineData(302)]
    [InlineData(307)]
    [InlineData(308)]
    public async Task A_redirect_is_not_followed(int redirect)
    {
        await using var other = await SystemOne.StartAsync();
        await using var upstream = await SystemOne.StartAsync();
        upstream.Respond = _ => new FakeResponse(redirect, "{}")
        {
            Headers = new Dictionary<string, string> { ["Location"] = $"{other.Origin}/v1/systemone" },
        };
        await using var user = new BrokerSandbox();
        await user.SetUpWithEndpointAsync(upstream.Origin);
        await user.UnlockAsync();
        using var connection = user.Connect();

        var (status, _, _) = await connection.ForwardAsync();
        var answer = await user.AskAsync();

        Assert.Equal((redirect, Contracts.ExitCodes.UpstreamFailed), (status, answer.ExitCode));
        Assert.Equal(2, upstream.Requests.Count);
        Assert.Empty(other.Requests);
    }
}
