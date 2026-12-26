using Tdkd.Contracts;
using Tdkd.Contracts.Configuration;
using Tdkd.Contracts.Protocol;
using Tdkd.TestSupport.Upstream;

namespace Tdkd.Client.Tests.Transport;

public sealed class UpstreamOutcomeTests : IDisposable
{
    private static readonly string[] Ask = ["is", "--question", "Sample?", "--profile", "sample-dev"];

    private readonly ClientHarness _client = new();

    public void Dispose() => _client.Dispose();

    [Theory]
    [InlineData(400, ExitCodes.UpstreamRequestRejected)]
    [InlineData(401, ExitCodes.UpstreamAuthRejected)]
    [InlineData(402, ExitCodes.UpstreamAuthRejected)]
    [InlineData(403, ExitCodes.UpstreamAuthRejected)]
    [InlineData(404, ExitCodes.UpstreamRequestRejected)]
    [InlineData(408, ExitCodes.UpstreamFailed)]
    [InlineData(409, ExitCodes.UpstreamFailed)]
    [InlineData(413, ExitCodes.UpstreamRequestRejected)]
    [InlineData(422, ExitCodes.UpstreamRequestRejected)]
    [InlineData(500, ExitCodes.UpstreamFailed)]
    [InlineData(503, ExitCodes.UpstreamFailed)]
    [InlineData(302, ExitCodes.UpstreamFailed)]
    public async Task An_upstream_status_decides_the_exit_code_without_another_attempt(int status, int exitCode)
    {
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);
        broker.Forward = _ => new FakeResponse(status, """{"error":{"message":"sample reason"}}""");

        var result = _client.Run(Ask);

        Assert.Equal((exitCode, ""), (result.ExitCode, result.Output));
        Assert.Contains($"openrouter answered with HTTP {status}", result.Error);
        Assert.Single(broker.Forwarded);
        Assert.Empty(_client.Pauses);
    }

    [Theory]
    [InlineData(429)]
    [InlineData(529)]
    public async Task A_busy_upstream_is_asked_again_with_growing_pauses(int status)
    {
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);
        broker.Forward = _ => broker.Forwarded.Count < 3 ? new FakeResponse(status, "{}") : FakeBroker.Noul(0.9);

        Assert.Equal(ExitCodes.Success, _client.Run(Ask).ExitCode);

        Assert.Equal([TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2)], _client.Pauses);
    }

    [Theory]
    [InlineData(429)]
    [InlineData(529)]
    public async Task An_upstream_that_stays_busy_is_a_failure(int status)
    {
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);
        broker.Forward = _ => new FakeResponse(status, "{}");

        Assert.Equal(ExitCodes.UpstreamFailed, _client.Run(Ask).ExitCode);

        Assert.Equal(4, broker.Forwarded.Count);
        Assert.Equal([1, 2, 4], _client.Pauses.Select(pause => pause.TotalSeconds));
    }

    [Fact]
    public async Task A_short_pause_that_the_upstream_asks_for_is_kept()
    {
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);
        broker.Forward = _ => broker.Forwarded.Count < 2 ? Busy(retryAfter: 10) : FakeBroker.Noul(0.9);

        Assert.Equal(ExitCodes.Success, _client.Run(Ask).ExitCode);

        Assert.Equal([TimeSpan.FromSeconds(10)], _client.Pauses);
    }

    [Fact]
    public async Task A_long_pause_that_the_upstream_asks_for_is_reported_instead()
    {
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);
        broker.Forward = _ => Busy(retryAfter: 3600);

        var result = _client.Run(Ask);

        Assert.Equal(ExitCodes.UpstreamFailed, result.ExitCode);
        Assert.Contains("3600 seconds", result.Error);
        Assert.Empty(_client.Pauses);
    }

    [Theory]
    [InlineData("""{"error":{"message":"sample reason","type":"invalid_request_error"}}""")]
    [InlineData("""{"detail":"sample reason"}""")]
    [InlineData("""{"detail":[{"loc":["body"],"msg":"sample reason","type":"missing"}]}""")]
    [InlineData("""{"result":null,"success":false,"errors":[{"code":5007,"message":"sample reason"}]}""")]
    public async Task The_reason_for_a_rejected_request_is_shown_in_every_documented_shape(string body)
    {
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);
        broker.Forward = _ => new FakeResponse(400, body);

        Assert.Contains("sample reason", _client.Run(Ask).Error);
    }

    [Theory]
    [InlineData("")]
    [InlineData("<html>")]
    [InlineData("[]")]
    [InlineData("""{"error":{"message":"\ud800"}}""")]
    public async Task A_rejected_request_without_a_readable_reason_is_still_reported(string body)
    {
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);
        broker.Forward = _ => new FakeResponse(400, body);

        Assert.Equal(ExitCodes.UpstreamRequestRejected, _client.Run(Ask).ExitCode);
    }

    [Fact]
    public async Task A_reason_cannot_drive_the_terminal_or_fake_a_second_line()
    {
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);
        broker.Forward = _ => new FakeResponse(400, "a\u001b[2Jb\ntdkd: c\u202e");

        var error = _client.Run(Ask).Error;

        Assert.Contains("HTTP 400: a [2Jb tdkd: c. The provider", error);
        Assert.Single(error.TrimEnd().Split('\n'));
    }

    [Fact]
    public async Task A_long_body_is_cut_and_an_empty_one_is_named()
    {
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);
        broker.Forward = _ => new FakeResponse(500, new string('x', 2001));
        var ofLong = _client.Run(Ask).Error;
        broker.Forward = _ => new FakeResponse(500, "");
        var ofEmpty = _client.Run(Ask).Error;

        Assert.Contains($"HTTP 500: {new string('x', 2000)}.... The provider failed", ofLong);
        Assert.Contains("HTTP 500 and an empty body. The provider failed", ofEmpty);
    }

    [Theory]
    [InlineData(401, "The provider does not accept the key")]
    [InlineData(402, "The account has no credit left or reached its limit")]
    [InlineData(403, "The provider refuses this key or this model")]
    public async Task The_body_of_a_credential_error_is_shown_as_it_came(int status, string advice)
    {
        const string Body = """{"error":"Incorrect key: sk-sa...mple","hint":"sample hint"}""";
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);
        broker.Forward = _ => new FakeResponse(status, Body);

        Assert.StartsWith($"tdkd: openrouter answered with HTTP {status}: {Body}. {advice}. ", _client.Run(Ask).Error);
    }

    [Theory]
    [InlineData(BrokerErrorCodes.BudgetExhausted, ExitCodes.BudgetExhausted, "Stop sending requests and tell the user")]
    [InlineData(BrokerErrorCodes.ProfileNotUnlocked, ExitCodes.ProfileNotUnlocked, "tdkd-broker unlock --profile sample-dev")]
    [InlineData(BrokerErrorCodes.ProfileNotFound, ExitCodes.ProfileInvalid, "sample message")]
    [InlineData(BrokerErrorCodes.ModelNotAllowed, ExitCodes.NotAllowed, "sample message")]
    [InlineData(BrokerErrorCodes.RouteNotAllowed, ExitCodes.NotAllowed, "sample message")]
    [InlineData(BrokerErrorCodes.RequestTooLarge, ExitCodes.InvalidUsage, "sample message")]
    [InlineData(BrokerErrorCodes.UpstreamTimeout, ExitCodes.UpstreamFailed, "sample message")]
    [InlineData(BrokerErrorCodes.UpstreamTlsFailed, ExitCodes.UpstreamFailed, "sample message")]
    [InlineData(BrokerErrorCodes.ProtocolMismatch, ExitCodes.ProtocolMismatch, "same version")]
    [InlineData(BrokerErrorCodes.InternalError, ExitCodes.InternalError, "sample message")]
    [InlineData("sample_code_of_a_newer_broker", ExitCodes.InternalError, "sample_code_of_a_newer_broker")]
    public async Task An_error_of_the_broker_itself_is_not_taken_for_an_upstream_status(
        string code, int exitCode, string mentioned)
    {
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);
        broker.Forward = _ => FakeBroker.Error(code);

        var result = _client.Run(Ask);

        Assert.Equal((exitCode, ""), (result.ExitCode, result.Output));
        Assert.Contains(mentioned, result.Error);
        Assert.Single(broker.Forwarded);
        Assert.Empty(_client.Pauses);
    }

    [Fact]
    public async Task A_used_up_budget_names_the_command_that_raises_it_in_the_broker_that_answered()
    {
        await using var user = await FakeBroker.StartAsync(_client.UserSocket);
        user.Forward = _ => FakeBroker.Error(BrokerErrorCodes.BudgetExhausted);
        var ofUser = _client.Run(Ask);
        await using var service = await FakeBroker.StartAsync(_client.ServiceSocket);
        service.Forward = user.Forward;
        _client.UseService();
        var ofService = _client.Run(Ask);

        const string Command = "budget set --profile sample-dev --provider openrouter";
        Assert.Equal((ExitCodes.BudgetExhausted, ExitCodes.BudgetExhausted), (ofUser.ExitCode, ofService.ExitCode));
        Assert.Contains($"'tdkd-broker {Command}' in their own terminal", ofUser.Error);
        Assert.Contains("and then 'tdkd-broker unlock'", ofUser.Error);
        Assert.Contains(
            $"'{ServicePaths.AdministratorCommandFor(_client.User.Os, $"{Command} --service")}' in "
            + Guidance.AdministratorTerminal(_client.User.Os),
            ofService.Error);
        Assert.DoesNotContain("unlock", ofService.Error);
    }

    [Fact]
    public async Task A_refusal_of_the_model_is_neither_an_answer_nor_an_upstream_failure()
    {
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);
        broker.Forward = _ => new FakeResponse(200, """{"answers":{"answer":{"type":"refusal"}}}""");

        var result = _client.Run(Ask);

        Assert.Equal((ExitCodes.ModelRefused, ""), (result.ExitCode, result.Output));
        Assert.Contains("this is not a no", result.Error);
    }

    [Fact]
    public async Task A_response_that_is_too_large_is_not_paid_for_again()
    {
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);
        broker.Forward = _ => new FakeResponse(200, new string(' ', (16 * 1024 * 1024) + 1));

        var result = _client.Run(Ask);

        Assert.Equal(ExitCodes.UpstreamFailed, result.ExitCode);
        Assert.Contains("larger than 16 MiB", result.Error);
        Assert.Single(broker.Forwarded);
        Assert.Empty(_client.Pauses);
    }

    [Fact]
    public async Task A_response_without_an_answer_is_an_upstream_failure()
    {
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);
        broker.Forward = _ => new FakeResponse(200, "{}");

        Assert.Equal(ExitCodes.UpstreamFailed, _client.Run(Ask).ExitCode);
    }

    private static FakeResponse Busy(int retryAfter) => new(429, "{}")
    {
        Headers = new Dictionary<string, string> { ["Retry-After"] = $"{retryAfter}" },
    };
}
