using System.Text.Json.Nodes;
using Tdkd.Client.Fallback;
using Tdkd.Client.Tests.Transport;
using Tdkd.Client.Transport;
using Tdkd.Contracts;
using Tdkd.Contracts.Configuration;
using Tdkd.Contracts.Protocol;
using Tdkd.Contracts.Upstream;
using Tdkd.TestSupport.Upstream;

namespace Tdkd.Client.Tests.Commands;

/// <summary>
/// Asks through a list of three models. The first two belong to one provider, so a test sees whether only the model or the
/// whole provider is given up.
/// </summary>
public sealed class ModelOrderTests : IDisposable
{
    private const string First = "openrouter/sample-model-1";
    private const string Second = "openrouter/sample-model-2";
    private const string Third = "typesafe/sample-model-3";

    private static readonly string[] Ask = ["is", "--question", "Sample?"];

    private readonly ClientHarness _client = new();

    public ModelOrderTests()
    {
        _client.Variables["TDKD_PROFILE"] = "sample-dev";
        UseList(First, Second, Third);
    }

    public void Dispose() => _client.Dispose();

    [Theory]
    [InlineData(403, "forbidden", null, 1, """{"error":{"message":"sample reason"}}""")]
    [InlineData(403, "forbidden", "permission_denied", 1, """{"error":{"code":403,"metadata":{"error_type":"permission_denied"}}}""")]
    [InlineData(429, "rate_limited", "rate_limit_exceeded", 4, """{"error":{"code":429,"metadata":{"error_type":"rate_limit_exceeded"}}}""")]
    [InlineData(529, "overloaded", null, 4, "{}")]
    [InlineData(500, "upstream_failed", null, 1, "sample reason")]
    [InlineData(503, "upstream_failed", null, 1, "{}")]
    [InlineData(408, "upstream_failed", null, 1, "{}")]
    [InlineData(409, "upstream_failed", null, 1, "{}")]
    [InlineData(400, "request_rejected", "sample_degraded", 1, """{"error":{"code":"sample_degraded"}}""")]
    [InlineData(404, "request_rejected", null, 1, "{}")]
    [InlineData(422, "request_rejected", null, 1, "{}")]
    [InlineData(413, "request_rejected", null, 1, "{}")]
    [InlineData(302, "upstream_failed", null, 1, "")]
    [InlineData(200, "unusable_answer", null, 1, "<html>")]
    [InlineData(200, "unusable_answer", null, 1, """{"answers":{"answer":{"type":"noul","noul":7}}}""")]
    [InlineData(200, "unusable_answer", null, 1, """{"answers":{"answer":{"type":"choice","\ud800":1}}}""")]
    [InlineData(200, "unusable_answer", "provider_unavailable", 1, """{"error":{"code":502,"metadata":{"error_type":"provider_unavailable"}}}""")]
    public async Task A_failure_of_one_model_leads_to_the_next_one_of_the_same_provider(
        int status, string reason, string? code, int attempts, string body)
    {
        await using var broker = await StartAsync(First, new FakeResponse(status, body));

        var result = _client.Run(Ask);

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Equal([.. Enumerable.Repeat(First, attempts), Second], AskedIn(broker));
        Assert.Equal(
            $$"""[{"provider":"openrouter","model":"sample-model-1","reason":"{{reason}}","status":{{status}}{{(code is null ? "" : $",\"provider_code\":\"{code}\"")}}}]""",
            FallbackIn(result));
        var line = Assert.Single(LinesOf(result.Error));
        Assert.StartsWith($"tdkd: {First} gave no answer: openrouter answered with HTTP {status}", line);
        Assert.EndsWith(". Asking the next model", line);
    }

    [Theory]
    [InlineData(BrokerErrorCodes.UpstreamTimeout, "timeout", "gave no answer")]
    [InlineData(BrokerErrorCodes.UpstreamUnreachable, "unreachable", "gave no answer")]
    [InlineData(BrokerErrorCodes.UpstreamResponseTooLarge, "unusable_answer", "gave no answer")]
    [InlineData(BrokerErrorCodes.ModelNotAllowed, "model_not_allowed", "is skipped")]
    [InlineData(BrokerErrorCodes.BindingNotFound, "provider_not_available", "is skipped")]
    [InlineData(BrokerErrorCodes.RouteNotAllowed, "provider_not_available", "is skipped")]
    public async Task A_failure_that_the_broker_reports_for_one_model_leads_to_the_next_one(
        string code, string reason, string what)
    {
        await using var broker = await StartAsync(First, FakeBroker.Error(code));

        var result = _client.Run(Ask);

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Equal([First, Second], AskedIn(broker));
        Assert.Equal(
            $$"""[{"provider":"openrouter","model":"sample-model-1","reason":"{{reason}}"}]""", FallbackIn(result));
        Assert.Equal(
            [$"tdkd: {First} {what}: the broker refused the request: sample message ({code}). Asking the next model"],
            LinesOf(result.Error));
    }

    [Fact]
    public async Task A_response_that_is_too_large_for_the_client_leads_to_the_next_model()
    {
        await using var broker = await StartAsync(First, new FakeResponse(200, new string(' ', (16 * 1024 * 1024) + 1)));

        var result = _client.Run(Ask);

        Assert.Equal([First, Second], AskedIn(broker));
        Assert.Equal(
            """[{"provider":"openrouter","model":"sample-model-1","reason":"unusable_answer"}]""", FallbackIn(result));
    }

    [Theory]
    [InlineData(401, "unauthorized", null, "{}")]
    [InlineData(402, "account_limit", null, "{}")]
    [InlineData(403, "account_limit", "openrouter_key_limit", """{"error":{"metadata":{"limit_source":"openrouter_key_limit"}}}""")]
    [InlineData(429, "account_limit", "openrouter_credits", """{"error":{"metadata":{"limit_source":"openrouter_credits"}}}""")]
    [InlineData(200, "account_limit", "openrouter_credits", """{"error":{"metadata":{"limit_source":"openrouter_credits"}}}""")]
    public async Task A_failure_of_the_account_skips_the_other_models_of_the_provider(
        int status, string reason, string? code, string body)
    {
        await using var broker = await StartAsync(First, new FakeResponse(status, body));

        var result = _client.Run(Ask);

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Equal([First, Third], AskedIn(broker));
        Assert.Empty(_client.Pauses);
        Assert.Equal(
            $$"""[{"provider":"openrouter","model":"sample-model-1","reason":"{{reason}}","status":{{status}}{{(code is null ? "" : $",\"provider_code\":\"{code}\"")}}},{"provider":"openrouter","model":"sample-model-2","reason":"same_provider"}]""",
            FallbackIn(result));
        var lines = LinesOf(result.Error);
        Assert.Equal(2, lines.Length);
        Assert.StartsWith($"tdkd: {First} gave no answer: openrouter answered with HTTP {status}", lines[0]);
        Assert.Equal(
            $"tdkd: {Second} is skipped: the failure before was one of the whole account at this provider. Asking the next model",
            lines[1]);
    }

    [Fact]
    public async Task A_property_name_that_is_not_valid_text_does_not_hide_an_answer()
    {
        await using var broker = await StartAsync(
            First, new FakeResponse(200, """{"answers":{"answer":{"type":"noul","noul":0.9}},"\ud800 a name that is long enough":1}"""));

        var result = _client.Run(Ask);

        Assert.Equal((ExitCodes.Success, ""), (result.ExitCode, result.Error));
        Assert.Equal([First], AskedIn(broker));
    }

    [Fact]
    public async Task A_property_name_that_is_not_valid_text_does_not_hide_a_refusal()
    {
        await using var broker = await StartAsync(First, new FakeResponse(
            403, """{"error":{"metadata":{"error_type":"content_policy_violation","\ud800 a name that is long enough":1}}}"""));

        var result = _client.Run(Ask);

        Assert.Equal(ExitCodes.ModelRefused, result.ExitCode);
        Assert.Equal([First], AskedIn(broker));
    }

    [Fact]
    public async Task A_used_up_budget_skips_the_provider_and_does_not_tell_the_agent_to_stop()
    {
        await using var broker = await StartAsync(First, FakeBroker.Error(BrokerErrorCodes.BudgetExhausted));

        var result = _client.Run(Ask);

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Equal([First, Third], AskedIn(broker));
        Assert.Equal(
            """[{"provider":"openrouter","model":"sample-model-1","reason":"budget"},{"provider":"openrouter","model":"sample-model-2","reason":"same_provider"}]""",
            FallbackIn(result));
        Assert.DoesNotContain("Stop sending", result.Error);
    }

    [Fact]
    public async Task A_provider_that_asks_for_a_long_pause_is_left_at_once()
    {
        await using var broker = await StartAsync(First, Busy(retryAfter: 31));

        var result = _client.Run(Ask);

        Assert.Equal([First, Second], AskedIn(broker));
        Assert.Empty(_client.Pauses);
        Assert.Contains("\"reason\":\"rate_limited\",\"status\":429", FallbackIn(result));
    }

    [Theory]
    [InlineData(403, """{"error":{"metadata":{"error_type":"content_policy_violation"}}}""")]
    [InlineData(200, """{"error":{"metadata":{"error_type":"refusal"}}}""")]
    [InlineData(200, """{"answers":{"answer":{"type":"refusal"}}}""")]
    public async Task A_refusal_is_not_taken_to_another_model(int status, string body)
    {
        await using var broker = await StartAsync(First, new FakeResponse(status, body));

        var result = _client.Run(Ask);

        Assert.Equal((ExitCodes.ModelRefused, ""), (result.ExitCode, result.Output));
        Assert.Equal([First], AskedIn(broker));
        Assert.StartsWith($"tdkd: openrouter answered with HTTP {status}", Assert.Single(LinesOf(result.Error)));
        Assert.Contains("this is not a no", result.Error);
    }

    [Theory]
    [InlineData(BrokerErrorCodes.UpstreamTlsFailed, ExitCodes.UpstreamFailed)]
    [InlineData(BrokerErrorCodes.UpstreamResponseWithheld, ExitCodes.UpstreamFailed)]
    [InlineData(BrokerErrorCodes.RequestTooLarge, ExitCodes.InvalidUsage)]
    [InlineData(BrokerErrorCodes.InvalidRequest, ExitCodes.InvalidUsage)]
    [InlineData(BrokerErrorCodes.ProfileNotUnlocked, ExitCodes.ProfileNotUnlocked)]
    [InlineData(BrokerErrorCodes.ProfileNotFound, ExitCodes.ProfileInvalid)]
    [InlineData(BrokerErrorCodes.InternalError, ExitCodes.InternalError)]
    [InlineData(BrokerErrorCodes.ProtocolMismatch, ExitCodes.ProtocolMismatch)]
    [InlineData("sample_code_of_a_newer_broker", ExitCodes.InternalError)]
    public async Task A_failure_that_is_not_one_of_the_model_stops_the_list(string code, int exitCode)
    {
        await using var broker = await StartAsync(First, FakeBroker.Error(code));

        var result = _client.Run(Ask);

        Assert.Equal((exitCode, ""), (result.ExitCode, result.Output));
        Assert.Equal([First], AskedIn(broker));
        Assert.DoesNotContain("next model", Assert.Single(LinesOf(result.Error)));
    }

    [Fact]
    public async Task Another_protocol_version_in_the_middle_stops_the_list()
    {
        await using var broker = await StartAsync();
        broker.Forward = _ =>
        {
            broker.ProtocolVersion = "2";
            return new FakeResponse(500, "{}");
        };

        Assert.Equal(ExitCodes.ProtocolMismatch, _client.Run(Ask).ExitCode);

        Assert.Equal([First], AskedIn(broker));
    }

    [Fact]
    public async Task A_broker_that_goes_away_stops_the_list()
    {
        await using var broker = await StartAsync();
        broker.Forward = _ => null;

        var result = _client.Run(Ask);

        Assert.Equal((ExitCodes.BrokerLocked, ""), (result.ExitCode, result.Output));
        Assert.Equal([First, First], AskedIn(broker));
    }

    [Fact]
    public void Without_a_broker_nothing_of_the_list_is_tried()
    {
        var result = _client.Run(Ask);

        Assert.Equal(ExitCodes.BrokerLocked, result.ExitCode);
        Assert.Single(LinesOf(result.Error));
    }

    [Fact]
    public async Task A_command_that_is_canceled_asks_no_other_model()
    {
        var profile = FakeBroker.ProfileWith("sample-dev", FakeBroker.Binding(ProviderNames.OpenRouter));
        using var error = new StringWriter();
        var walk = new ModelOrderWalk(
            profile,
            [new ModelChoice("openrouter", "sample-model-1"), new ModelChoice("openrouter", "sample-model-2")],
            new BrokerGuidance(ProtectionLevel.L1, OsFamily.Linux),
            new SendWindow(_client.Clock),
            error);
        var asked = 0;

        await Assert.ThrowsAsync<OperationCanceledException>(() => walk.RunAsync(
            (_, _, _) =>
            {
                asked++;
                throw new OperationCanceledException();
            },
            TestContext.Current.CancellationToken));

        Assert.Equal((1, ""), (asked, error.ToString()));
    }

    [Fact]
    public async Task An_entry_that_stops_the_list_gives_the_exit_code_and_the_earlier_failures_stay_visible()
    {
        await using var broker = await StartAsync();
        broker.Forward = request => NameOf(request) == First
            ? new FakeResponse(400, "{}")
            : FakeBroker.Error(BrokerErrorCodes.UpstreamTlsFailed);

        var result = _client.Run(Ask);

        Assert.Equal((ExitCodes.UpstreamFailed, ""), (result.ExitCode, result.Output));
        Assert.Equal([First, Second], AskedIn(broker));
        var lines = LinesOf(result.Error);
        Assert.Equal(2, lines.Length);
        Assert.StartsWith($"tdkd: {First} gave no answer: ", lines[0]);
        Assert.Equal("tdkd: the broker refused the request: sample message (upstream_tls_failed)", lines[1]);
    }

    [Fact]
    public async Task When_every_model_fails_the_first_one_gives_the_exit_code()
    {
        await using var broker = await StartAsync();
        broker.Forward = request => new FakeResponse(NameOf(request) == First ? 403 : 500, $"sample reason of {NameOf(request)}");

        var result = _client.Run(Ask);

        Assert.Equal((ExitCodes.UpstreamAuthRejected, ""), (result.ExitCode, result.Output));
        Assert.Equal([First, Second, Third], AskedIn(broker));
        Assert.Equal(
            [
                $"tdkd: {First} gave no answer: openrouter answered with HTTP 403: sample reason of {First}. Asking the next model",
                $"tdkd: {Second} gave no answer: openrouter answered with HTTP 500: sample reason of {Second}. Asking the next model",
                $"tdkd: {Third} gave no answer: typesafe answered with HTTP 500: sample reason of {Third}. It was the last model of the list",
                "tdkd: no model in the list of the profile sample-dev gave an answer; the lines above say why. "
                    + $"About {First}: The provider refuses this key or this model. Ask the user to check in the account at the "
                    + "provider what the key may use",
            ],
            LinesOf(result.Error));
    }

    [Fact]
    public async Task The_first_model_answers_without_a_trace_of_the_list()
    {
        await using var broker = await StartAsync();

        var result = _client.Run(Ask);

        Assert.Equal((ExitCodes.Success, ""), (result.ExitCode, result.Error));
        Assert.Equal([First], AskedIn(broker));
        Assert.Equal(
            """{"kind":"noul","schema_version":1,"answer":true,"p":0.9,"model":"sample-model-1","provider":"openrouter","profile":"sample-dev","usage":{"input_tokens":12,"output_tokens":3}}""",
            result.Output.TrimEnd());
    }

    [Fact]
    public async Task The_answer_of_another_model_ends_with_the_ones_before_it()
    {
        await using var broker = await StartAsync(First, new FakeResponse(403, "{}"));

        Assert.Equal(
            """{"kind":"noul","schema_version":1,"answer":true,"p":0.9,"model":"sample-model-1","provider":"openrouter","profile":"sample-dev","usage":{"input_tokens":12,"output_tokens":3},"fallback_from":[{"provider":"openrouter","model":"sample-model-1","reason":"forbidden","status":403}]}""",
            _client.Run(Ask).Output.TrimEnd());
    }

    [Fact]
    public async Task Another_provider_gets_the_request_in_its_own_format()
    {
        UseList("openrouter/sample-model-1", "openai", "sample-endpoint/sample-model-4");
        await using var broker = await StartAsync();
        broker.Status = StatusWith(
            FakeBroker.Binding(ProviderNames.OpenRouter),
            FakeBroker.Binding(ProviderNames.OpenAi),
            FakeBroker.Binding("sample-endpoint", WireFormat.GeminiDecisions));
        broker.Forward = request => request.Headers[BrokerProtocol.BindingHeader] switch
        {
            "openrouter" => new FakeResponse(500, "{}"),
            "openai" => new FakeResponse(400, "{}"),
            _ => FakeBroker.Noul(0.9),
        };

        var result = _client.Run(Ask);

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Equal(["openrouter/sample-model-1", "openai/gpt-6-luna", "sample-endpoint/sample-model-4"], AskedIn(broker));
        Assert.Equal(
            ["/api/v1/decisions", "/v1/decisions", "/v1beta/decisions"],
            broker.Forwarded.Select(request => request.Headers[BrokerProtocol.UpstreamPathHeader]));
        var bodies = broker.Forwarded.Select(request => JsonNode.Parse(request.Body)!).ToList();
        Assert.Equal("Sample?", (string?)bodies[0]["state"]);
        Assert.Equal("noul", (string?)bodies[0]["questions"]!["answer"]!["type"]);
        Assert.Equal("Sample?", (string?)bodies[1]["input"]);
        Assert.Equal("predicate", (string?)bodies[1]["questions"]![0]!["type"]);
        Assert.Equal("Sample?", (string?)bodies[2]["input"]);
        Assert.Contains("\"provider\":\"sample-endpoint\"", result.Output);
        Assert.Contains("\"provider\":\"openai\",\"model\":\"gpt-6-luna\",\"reason\":\"request_rejected\"", FallbackIn(result));
    }

    [Fact]
    public async Task Entries_that_cannot_answer_are_skipped_without_a_request()
    {
        UseList("gemini", "gemini/sample-model-5", "openrouter/sample-model-1", "openrouter/sample-model-2");
        await using var broker = await StartAsync();
        broker.Status = StatusWith(
            FakeBroker.Binding(ProviderNames.OpenRouter) with { AllowedModels = ["sample-model-2", "sample-model-3"] });

        var result = _client.Run(Ask);

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Equal(["openrouter/sample-model-2"], AskedIn(broker));
        Assert.Equal(
            """[{"provider":"gemini","reason":"provider_not_available"},{"provider":"gemini","model":"sample-model-5","reason":"provider_not_available"},{"provider":"openrouter","model":"sample-model-1","reason":"model_not_allowed"}]""",
            FallbackIn(result));
        Assert.Equal(
            [
                "tdkd: gemini is skipped: the profile sample-dev has no provider or endpoint named gemini. Asking the next model",
                "tdkd: gemini/sample-model-5 is skipped: the profile sample-dev has no provider or endpoint named gemini. Asking the next model",
                "tdkd: openrouter/sample-model-1 is skipped: the user did not allow the model sample-model-1 for openrouter. Asking the next model",
            ],
            LinesOf(result.Error));
    }

    [Fact]
    public async Task A_provider_that_only_a_newer_client_supports_is_skipped()
    {
        UseList("sample-provider", First);
        await using var broker = await StartAsync();
        broker.Status = StatusWith(
            FakeBroker.Binding("sample-provider") with { Kind = BindingKind.Provider }, FakeBroker.Binding(ProviderNames.OpenRouter));

        var result = _client.Run(Ask);

        Assert.Equal([First], AskedIn(broker));
        Assert.Equal("""[{"provider":"sample-provider","reason":"provider_not_available"}]""", FallbackIn(result));
        Assert.Contains("this version of tdkd does not support the provider sample-provider", result.Error);
    }

    /// <summary>A broker without any provider of the list has nothing to send, and the first entry says why.</summary>
    [Fact]
    public async Task When_every_entry_is_skipped_the_first_one_gives_the_exit_code()
    {
        UseList("gemini", "cloudflare");
        await using var broker = await StartAsync();

        var result = _client.Run(Ask);

        Assert.Equal((ExitCodes.NotAllowed, ""), (result.ExitCode, result.Output));
        Assert.Empty(broker.Forwarded);
        Assert.Contains("It has: openrouter, typesafe", LinesOf(result.Error)[^1]);
    }

    [Fact]
    public async Task A_state_that_is_too_long_for_one_model_goes_to_the_next_one()
    {
        UseList("openrouter/cloudflare/clef-flash", Second);
        await using var broker = await StartAsync();
        ClientHarness.WriteFile(_client.PathOf("state.txt"), new string('x', 2_500));

        var result = _client.Run([.. Ask, "--state-file", _client.PathOf("state.txt")]);

        Assert.Equal([Second], AskedIn(broker));
        Assert.Equal(
            """[{"provider":"openrouter","model":"cloudflare/clef-flash","reason":"state_too_long"}]""", FallbackIn(result));
        Assert.StartsWith(
            "tdkd: openrouter/cloudflare/clef-flash is skipped: the state is 2500 bytes long", Assert.Single(LinesOf(result.Error)));
    }

    [Fact]
    public async Task The_same_model_is_not_asked_twice_even_when_one_entry_leaves_it_out()
    {
        UseList("typesafe", "typesafe/jev-1.16.0", Second);
        await using var broker = await StartAsync("typesafe/jev-1.16.0", new FakeResponse(500, "{}"));

        var result = _client.Run(Ask);

        Assert.Equal(["typesafe/jev-1.16.0", Second], AskedIn(broker));
        Assert.Equal(
            """[{"provider":"typesafe","model":"jev-1.16.0","reason":"upstream_failed","status":500},{"provider":"typesafe","model":"jev-1.16.0","reason":"duplicate"}]""",
            FallbackIn(result));
        Assert.Contains("is skipped: the list has the same provider and model before. ", result.Error);
    }

    /// <summary>The path names the model by its full id, and the list of allowed models holds that one.</summary>
    [Fact]
    public async Task The_short_name_of_the_Cloudflare_model_is_the_same_model()
    {
        UseList("cloudflare/sample-model-6", "cloudflare/clef-2", "cloudflare/@cf/cloudflare/clef-2", Second);
        await using var broker = await StartAsync();
        broker.Status = StatusWith(
            FakeBroker.Binding(ProviderNames.Cloudflare) with { AllowedModels = ["@cf/cloudflare/clef-2"] },
            FakeBroker.Binding(ProviderNames.OpenRouter));
        broker.Forward = request => NameOf(request) == Second ? FakeBroker.Noul(0.9) : new FakeResponse(500, "{}");

        var result = _client.Run(Ask);

        Assert.Equal(["cloudflare/clef-2", Second], AskedIn(broker));
        Assert.Equal(
            """[{"provider":"cloudflare","model":"sample-model-6","reason":"model_not_allowed"},{"provider":"cloudflare","model":"clef-2","reason":"upstream_failed","status":500},{"provider":"cloudflare","model":"@cf/cloudflare/clef-2","reason":"duplicate"}]""",
            FallbackIn(result));
    }

    [Fact]
    public async Task An_entry_without_a_model_uses_the_only_one_that_is_allowed()
    {
        UseList("openrouter");
        await using var broker = await StartAsync();
        broker.Status = StatusWith(FakeBroker.Binding(ProviderNames.OpenRouter) with { AllowedModels = ["sample-model-2"] });

        Assert.Equal(ExitCodes.Success, _client.Run(Ask).ExitCode);

        Assert.Equal([Second], AskedIn(broker));
    }

    [Theory]
    [InlineData("--no-fallback")]
    [InlineData("--no-fallback", "--profile", "sample-dev")]
    public async Task Without_a_fallback_the_first_model_fails_like_a_single_one(params string[] more)
    {
        await using var broker = await StartAsync(First, new FakeResponse(403, "{}"));

        var result = _client.Run([.. Ask, .. more]);

        Assert.Equal((ExitCodes.UpstreamAuthRejected, ""), (result.ExitCode, result.Output));
        Assert.Equal([First], AskedIn(broker));
        Assert.StartsWith(
            "tdkd: openrouter answered with HTTP 403: {}. The provider refuses this key or this model",
            Assert.Single(LinesOf(result.Error)));
    }

    [Fact]
    public async Task Every_command_that_asks_a_model_can_be_kept_from_a_fallback()
    {
        await using var broker = await StartAsync(First, new FakeResponse(403, "{}"));

        var results = new[]
        {
            _client.RunWithInput("""{"kind":"noul","question":"Sample?","state":"sample"}""", "decide", "--no-fallback"),
            _client.Run("is", "--question", "Sample?", "--no-fallback"),
            _client.Run("choose", "--question", "Which?", "--option", "a", "--option", "b", "--no-fallback"),
            _client.Run("score", "--question", "How?", "--option", "a", "--option", "b", "--no-fallback"),
        };

        Assert.All(results, result => Assert.Equal(ExitCodes.UpstreamAuthRejected, result.ExitCode));
        Assert.Equal([First, First, First, First], AskedIn(broker));
    }

    [Theory]
    [InlineData("openrouter/typesafe/jev-1.16", "--provider", "openrouter")]
    [InlineData("openrouter/sample-model-7", "--model", "sample-model-7")]
    public async Task A_provider_or_model_that_the_caller_names_replaces_the_list(string asked, params string[] more)
    {
        await using var broker = await StartAsync(asked, new FakeResponse(500, "{}"));

        var result = _client.Run([.. Ask, .. more]);

        Assert.Equal((ExitCodes.UpstreamFailed, ""), (result.ExitCode, result.Output));
        Assert.Equal([asked], AskedIn(broker));
        Assert.Single(LinesOf(result.Error));
    }

    [Theory]
    [InlineData("\"sample-model-7\"", "openrouter/sample-model-7")]
    [InlineData("null", First)]
    public async Task A_model_in_the_request_replaces_the_list(string model, string asked)
    {
        await using var broker = await StartAsync();

        var result = _client.RunWithInput(
            $$"""{"kind":"noul","question":"Sample?","state":"sample","model":{{model}}}""", "decide");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Equal([asked], AskedIn(broker));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"model_order":[]}""")]
    [InlineData("""{"model_order":[{"profile":"sample-other","models":[{"provider":"typesafe"}]}]}""")]
    public async Task Without_a_list_for_the_profile_its_default_is_the_only_one_asked(string config)
    {
        _client.WriteConfig(config);
        await using var broker = await StartAsync("openrouter/typesafe/jev-1.16", new FakeResponse(500, "{}"));

        var plain = _client.Run(Ask);
        var withoutFallback = _client.Run([.. Ask, "--no-fallback"]);

        Assert.Equal((ExitCodes.UpstreamFailed, ""), (plain.ExitCode, plain.Output));
        Assert.Equal(plain, withoutFallback);
        Assert.Equal(["openrouter/typesafe/jev-1.16", "openrouter/typesafe/jev-1.16"], AskedIn(broker));
        Assert.Equal(
            "tdkd: openrouter answered with HTTP 500: {}. The provider failed. Try again later",
            Assert.Single(LinesOf(plain.Error)));
    }

    [Fact]
    public async Task An_endpoint_without_a_key_is_never_a_part_of_the_list()
    {
        await using var local = await FakeUpstream.StartAsync();
        _client.WriteConfig(
            $$"""{"local_endpoints":[{"name":"sample-local","origin":"{{local.Origin}}","format":"systemone"}],"model_order":[{"profile":"sample-dev","models":[{"provider":"sample-local"},{"provider":"openrouter","model":"sample-model-1"}]}]}""");
        await using var broker = await StartAsync();

        var result = _client.Run(Ask);

        Assert.Equal([First], AskedIn(broker));
        Assert.Empty(local.Requests);
        Assert.Equal("""[{"provider":"sample-local","reason":"provider_not_available"}]""", FallbackIn(result));
    }

    private static FakeResponse Busy(int retryAfter) => new(429, "{}")
    {
        Headers = new Dictionary<string, string> { ["Retry-After"] = $"{retryAfter}" },
    };

    private static string NameOf(RecordedRequest request) =>
        $"{request.Headers[BrokerProtocol.BindingHeader]}/{(string?)JsonNode.Parse(request.Body)!["model"]}";

    private static IEnumerable<string> AskedIn(FakeBroker broker) => broker.Forwarded.Select(NameOf);

    private static string FallbackIn(ClientResult result) => JsonNode.Parse(result.Output)!["fallback_from"]!.ToJsonString();

    private static string[] LinesOf(string text) =>
        text.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);

    private static BrokerStatus StatusWith(params BindingStatus[] bindings) =>
        FakeBroker.StatusWith(FakeBroker.ProfileWith("sample-dev", bindings));

    /// <param name="entries">Each one as provider/model, or a provider alone.</param>
    private void UseList(params string[] entries) => _client.WriteConfig(new JsonObject
    {
        ["model_order"] = new JsonArray(new JsonObject
        {
            ["profile"] = "sample-dev",
            ["models"] = new JsonArray([.. entries.Select(entry => entry.Split('/', 2)).Select(parts => parts.Length == 1
                ? new JsonObject { ["provider"] = parts[0] }
                : new JsonObject { ["provider"] = parts[0], ["model"] = parts[1] })]),
        }),
    }.ToJsonString());

    /// <summary>A broker with both providers of the list, where every model but one answers.</summary>
    private async Task<FakeBroker> StartAsync(string? failing = null, FakeResponse? failure = null)
    {
        var broker = await FakeBroker.StartAsync(_client.UserSocket);
        broker.Status = StatusWith(FakeBroker.Binding(ProviderNames.OpenRouter), FakeBroker.Binding(ProviderNames.TypeSafe));
        broker.Forward = request => NameOf(request) == failing ? failure : FakeBroker.Noul(0.9);
        return broker;
    }
}
