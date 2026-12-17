using System.Text.Json.Nodes;
using Tdkd.Contracts;
using Tdkd.TestSupport.Upstream;

namespace Tdkd.Client.Tests.Commands;

/// <summary>No broker runs in any of these tests, which shows that a local endpoint does not need one.</summary>
public sealed class LocalEndpointTests : IDisposable
{
    private readonly ClientHarness _client = new();

    public void Dispose() => _client.Dispose();

    [Fact]
    public async Task A_local_endpoint_is_called_directly_with_the_model_from_the_settings()
    {
        await using var endpoint = await FakeUpstream.StartAsync();
        endpoint.Respond = _ => new FakeResponse(200, """{"answers":{"answer":{"type":"noul","noul":0.8}}}""");
        Declare(endpoint.Origin, "systemone", model: "sample-model-1");

        var result = Ask();

        Assert.Equal((ExitCodes.Success, ""), (result.ExitCode, result.Error));
        Assert.Equal(
            """{"kind":"noul","schema_version":1,"answer":true,"p":0.8,"model":"sample-model-1","provider":"sample-local","profile":"none"}""",
            result.Output.TrimEnd());
        var request = Assert.Single(endpoint.Requests);
        Assert.Equal(("POST", "/v1/systemone"), (request.Method, request.Target));
        Assert.Equal("sample-model-1", (string?)JsonNode.Parse(request.Body)!["model"]);
        Assert.DoesNotContain(request.Headers.Keys, name => name.StartsWith("X-Tdkd-", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("openai-decisions", "/v1/decisions", """{"answers":[{"type":"predicate","name":"answer","probability":0.8}]}""")]
    [InlineData("gemini-decisions", "/v1beta/decisions", """{"answers":{"answer":{"type":"noul","noul":0.8}}}""")]
    public async Task Each_format_uses_its_own_path_and_shape(string format, string path, string answer)
    {
        await using var endpoint = await FakeUpstream.StartAsync();
        endpoint.Respond = _ => new FakeResponse(200, answer);
        Declare(endpoint.Origin, format);

        Assert.Equal(ExitCodes.Success, Ask().ExitCode);

        Assert.Equal(path, Assert.Single(endpoint.Requests).Target);
    }

    [Fact]
    public async Task The_answer_names_the_selected_profile()
    {
        await using var endpoint = await FakeUpstream.StartAsync();
        endpoint.Respond = _ => new FakeResponse(200, """{"answers":{"answer":{"type":"noul","noul":0.8}}}""");
        Declare(endpoint.Origin, "systemone");

        Assert.Contains("\"profile\":\"sample-dev\"", Ask("--profile", "sample-dev").Output);
    }

    [Theory]
    [InlineData("https://upstream.example")]
    [InlineData("http://192.0.2.1:8080")]
    [InlineData("http://127.0.0.1:8080/path")]
    [InlineData("sample")]
    public void An_endpoint_that_is_not_a_loopback_origin_is_not_called(string origin)
    {
        Declare(origin, "systemone");

        var result = Ask();

        Assert.Equal(ExitCodes.NotAllowed, result.ExitCode);
        Assert.Contains("needs the broker", result.Error);
    }

    [Fact]
    public async Task A_local_endpoint_cannot_take_over_the_name_of_a_provider()
    {
        await using var endpoint = await FakeUpstream.StartAsync();
        _client.WriteConfig(
            $$"""{"local_endpoints":[{"name":"openrouter","origin":"{{endpoint.Origin}}","format":"systemone"}]}""");

        var result = _client.Run("is", "--question", "Sample?", "--provider", "openrouter");

        Assert.Equal(ExitCodes.BrokerLocked, result.ExitCode);
        Assert.Empty(endpoint.Requests);
    }

    [Fact]
    public async Task A_redirect_is_not_followed()
    {
        await using var elsewhere = await FakeUpstream.StartAsync();
        await using var endpoint = await FakeUpstream.StartAsync();
        endpoint.Respond = _ => new FakeResponse(307, "")
        {
            Headers = new Dictionary<string, string> { ["Location"] = elsewhere.Origin },
        };
        Declare(endpoint.Origin, "systemone");

        Assert.Equal(ExitCodes.UpstreamFailed, Ask().ExitCode);

        Assert.Empty(elsewhere.Requests);
    }

    [Fact]
    public async Task An_endpoint_that_does_not_run_is_an_upstream_failure()
    {
        string origin;
        await using (var endpoint = await FakeUpstream.StartAsync())
        {
            origin = endpoint.Origin;
        }

        Declare(origin, "systemone");

        var result = Ask();

        Assert.Equal(ExitCodes.UpstreamFailed, result.ExitCode);
        Assert.Contains($"the local endpoint {origin} cannot be reached", result.Error);
    }

    [Fact]
    public void Models_shows_the_model_of_a_local_endpoint()
    {
        Declare("http://127.0.0.1:8080", "systemone", model: "sample-model-1");

        var result = _client.Run("models", "--provider", "sample-local");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Equal(
            """{"schema_version":1,"providers":[{"provider":"sample-local","default_model":"sample-model-1"}]}""",
            result.Output.TrimEnd());
    }

    private ClientResult Ask(params string[] more) =>
        _client.Run(["is", "--question", "Sample?", "--provider", "sample-local", .. more]);

    private void Declare(string origin, string format, string? model = null)
    {
        var modelField = model is null ? "" : $", \"model\": \"{model}\"";
        _client.WriteConfig(
            $$"""{"local_endpoints":[{"name":"sample-local","origin":"{{origin}}","format":"{{format}}"{{modelField}}}]}""");
    }
}
