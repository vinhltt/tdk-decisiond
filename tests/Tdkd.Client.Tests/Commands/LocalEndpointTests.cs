using System.Collections.Concurrent;
using System.Diagnostics.Tracing;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using Tdkd.Client.Transport;
using Tdkd.Contracts;
using Tdkd.Contracts.Upstream;
using Tdkd.TestSupport.Sockets;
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

    [Theory]
    [InlineData("https://upstream.example")]
    [InlineData("https://localhost.example")]
    [InlineData("https://192.0.2.1")]
    [InlineData("https://[2001:db8::1]")]
    public void The_direct_client_takes_no_address_outside_this_machine(string origin)
    {
        Assert.Throws<ArgumentException>(() => new LocalEndpointClient(UpstreamOrigin.Parse(origin)));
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

    /// <summary>
    /// Where the hosts file has no entry for it, the system asks a DNS server for this name, and the answer may be another
    /// machine.
    /// </summary>
    [Theory]
    [InlineData("localhost")]
    [InlineData("LOCALHOST")]
    public async Task The_name_localhost_is_never_looked_up(string name)
    {
        await using var endpoint = await FakeUpstream.StartAsync();
        endpoint.Respond = _ => new FakeResponse(200, """{"answers":{"answer":{"type":"noul","noul":0.8}}}""");
        Declare(endpoint.Origin.Replace("127.0.0.1", name, StringComparison.Ordinal), "systemone");
        using var lookups = new LookupRecorder();

        var result = Ask();

        Assert.Equal((ExitCodes.Success, ""), (result.ExitCode, result.Error));
        Assert.Single(endpoint.Requests);
        Assert.DoesNotContain(lookups.Names, looked => looked.Contains("localhost", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("localhost")]
    [InlineData("[::1]")]
    public async Task An_endpoint_that_listens_only_on_the_IPv6_loopback_address_is_reached(string host)
    {
        // The client tries 127.0.0.1 first for the name, where another program could have the same port.
        using var port = new RefusedPort();
        using var listener = new TcpListener(IPAddress.IPv6Loopback, port.Number);
        try
        {
            listener.Start();
        }
        catch (SocketException exception) when (exception.SocketErrorCode != SocketError.AddressAlreadyInUse)
        {
            Assert.Skip($"This machine has no IPv6 loopback address: {exception.SocketErrorCode}");
        }

        var serving = AnswerOnceAsync(listener, """{"answers":{"answer":{"type":"noul","noul":0.8}}}""");
        Declare($"http://{host}:{port.Number}", "systemone");

        var result = Ask();

        Assert.Equal((ExitCodes.Success, ""), (result.ExitCode, result.Error));
        await serving;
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

    private static async Task AnswerOnceAsync(TcpListener listener, string answer)
    {
        using var client = await listener.AcceptTcpClientAsync();
        await using var stream = client.GetStream();
        var request = new StringBuilder();
        var buffer = new byte[4096];
        while (!request.ToString().Contains("\"questions\"", StringComparison.Ordinal))
        {
            var count = await stream.ReadAsync(buffer);
            Assert.NotEqual(0, count);
            request.Append(Encoding.UTF8.GetString(buffer, 0, count));
        }

        await stream.WriteAsync(Encoding.UTF8.GetBytes(
            $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {answer.Length}\r\nConnection: close\r\n\r\n{answer}"));
    }

    private ClientResult Ask(params string[] more) =>
        _client.Run(["is", "--question", "Sample?", "--provider", "sample-local", .. more]);

    private void Declare(string origin, string format, string? model = null)
    {
        var modelField = model is null ? "" : $", \"model\": \"{model}\"";
        _client.WriteConfig(
            $$"""{"local_endpoints":[{"name":"sample-local","origin":"{{origin}}","format":"{{format}}"{{modelField}}}]}""");
    }

    /// <summary>Collects the names that this process asks the system to resolve.</summary>
    private sealed class LookupRecorder : EventListener
    {
        private readonly ConcurrentQueue<string> _names = new();

        public IReadOnlyCollection<string> Names => _names;

        protected override void OnEventSourceCreated(EventSource eventSource)
        {
            if (eventSource.Name == "System.Net.NameResolution")
            {
                EnableEvents(eventSource, EventLevel.Informational);
            }
        }

        protected override void OnEventWritten(EventWrittenEventArgs eventData)
        {
            if (eventData is { EventName: "ResolutionStart", Payload: [string name, ..] })
            {
                _names.Enqueue(name);
            }
        }
    }
}
