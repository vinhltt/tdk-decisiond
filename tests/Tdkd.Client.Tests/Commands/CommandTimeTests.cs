using System.Text.Json.Nodes;
using Tdkd.Client.Tests.Transport;
using Tdkd.Contracts;
using Tdkd.Contracts.Protocol;
using Tdkd.TestSupport.Upstream;

namespace Tdkd.Client.Tests.Commands;

/// <summary>No request is sent later than 270 seconds after the start of the command. The clock of these tests is moved by hand.</summary>
public sealed class CommandTimeTests : IDisposable
{
    private const string List =
        """{"model_order":[{"profile":"sample-dev","models":[{"provider":"openrouter","model":"sample-model-1"},{"provider":"openrouter","model":"sample-model-2"},{"provider":"openrouter","model":"sample-model-3"}]}]}""";

    private static readonly string[] Ask = ["is", "--question", "Sample?"];

    private readonly ClientHarness _client = new();
    private readonly List<(string Model, double Second)> _sent = [];

    public CommandTimeTests() => _client.Variables["TDKD_PROFILE"] = "sample-dev";

    public void Dispose() => _client.Dispose();

    [Fact]
    public async Task A_single_model_gets_four_attempts_of_a_minute_with_the_longest_pauses()
    {
        await using var broker = await StartAsync(_ => (60, Busy));

        var result = _client.Run(Ask);

        Assert.Equal((ExitCodes.UpstreamFailed, ""), (result.ExitCode, result.Output));
        Assert.Equal([0, 90, 180, 270], _sent.Select(request => request.Second));
        Assert.Equal([30, 30, 30], _client.Pauses.Select(pause => pause.TotalSeconds));
        Assert.Contains("still limits the rate after the last attempt", result.Error);
    }

    [Fact]
    public async Task A_pause_that_would_end_too_late_is_not_waited_for()
    {
        await using var broker = await StartAsync(_ => (61, Busy));

        var result = _client.Run(Ask);

        Assert.Equal(ExitCodes.UpstreamFailed, result.ExitCode);
        Assert.Equal([0, 91, 182], _sent.Select(request => request.Second));
        Assert.Equal(2, _client.Pauses.Count);
    }

    [Fact]
    public async Task The_next_model_uses_the_time_that_was_too_short_for_the_pause()
    {
        _client.WriteConfig(List);
        await using var broker = await StartAsync(model => model == "sample-model-1" ? (61, Busy) : (1, FakeBroker.Noul(0.9)));

        var result = _client.Run(Ask);

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Equal(("sample-model-2", 243), _sent[^1]);
        Assert.Equal(4, _sent.Count);
    }

    [Theory]
    [InlineData(270, 2)]
    [InlineData(271, 1)]
    public async Task The_models_that_are_left_are_not_asked_when_the_time_is_up(int seconds, int count)
    {
        _client.WriteConfig(List);
        await using var broker = await StartAsync(model =>
            model == "sample-model-1" ? (seconds, new FakeResponse(403, "{}")) : (30, new FakeResponse(500, "{}")));

        var result = _client.Run(Ask);

        Assert.Equal((ExitCodes.UpstreamAuthRejected, ""), (result.ExitCode, result.Output));
        Assert.Equal(count, _sent.Count);
        var lines = result.Error.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(count + 1, lines.Length);
        Assert.EndsWith(". There is no time left to ask the next model", lines[^2]);
        Assert.Contains("No request is sent later than 270 seconds after the start, so these were not asked: ", lines[^1]);
        Assert.Contains("openrouter/sample-model-3. About openrouter/sample-model-1: The provider refuses", lines[^1]);
    }

    [Fact]
    public async Task The_time_to_read_the_request_counts_as_well()
    {
        await using var broker = await StartAsync(_ => (1, FakeBroker.Noul(0.9)));
        _client.OnStandardInput = () => _client.Clock.Advance(TimeSpan.FromSeconds(271));

        var result = _client.RunWithInput("""{"kind":"noul","question":"Sample?","state":"sample"}""", "decide");

        Assert.Equal((ExitCodes.UpstreamFailed, ""), (result.ExitCode, result.Output));
        Assert.Contains("the command has run for more than 270 seconds, so it sends no request any more", result.Error);
        Assert.Empty(_sent);
    }

    /// <summary>A pause of the system can be longer than the one that was asked for.</summary>
    [Fact]
    public async Task Nothing_is_sent_after_a_pause_that_took_too_long()
    {
        await using var broker = await StartAsync(_ => (1, Busy));
        _client.OnPause = () =>
        {
            _client.Clock.Advance(TimeSpan.FromSeconds(300));
            return Task.CompletedTask;
        };

        var result = _client.Run(Ask);

        Assert.Equal(ExitCodes.UpstreamFailed, result.ExitCode);
        Assert.Contains("HTTP 429", result.Error);
        Assert.Single(_sent);
    }

    [Theory]
    [InlineData(200, 2)]
    [InlineData(271, 1)]
    public async Task A_question_that_was_lost_with_its_broker_is_sent_again_only_in_time(int seconds, int count)
    {
        await using var broker = await StartAsync(_ => (seconds, null));

        Assert.Equal(ExitCodes.BrokerLocked, _client.Run(Ask).ExitCode);

        Assert.Equal(count, _sent.Count);
    }

    private static FakeResponse Busy => new(429, "{}")
    {
        Headers = new Dictionary<string, string> { ["Retry-After"] = "30" },
    };

    /// <param name="answer">How many seconds a model takes, and what it answers.</param>
    private async Task<FakeBroker> StartAsync(Func<string, (int Seconds, FakeResponse? Response)> answer)
    {
        var broker = await FakeBroker.StartAsync(_client.UserSocket);
        var start = _client.Clock.GetTimestamp();
        broker.Forward = request =>
        {
            var model = (string)JsonNode.Parse(request.Body)!["model"]!;
            _sent.Add((model, _client.Clock.GetElapsedTime(start).TotalSeconds));
            var (seconds, response) = answer(model);
            _client.Clock.Advance(TimeSpan.FromSeconds(seconds));
            return response;
        };
        return broker;
    }
}
