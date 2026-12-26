using Tdkd.Contracts;
using Tdkd.Contracts.Upstream;
using Tdkd.TestSupport.Upstream;

namespace Tdkd.Client.Tests.Transport;

/// <summary>
/// The error code in a body can say more than the HTTP status. Every body has the shape that the provider documents.
/// </summary>
public sealed class UpstreamErrorCodeTests : IDisposable
{
    private readonly ClientHarness _client = new();

    public void Dispose() => _client.Dispose();

    [Theory]
    [InlineData(ProviderNames.Gemini, 400, """{"error":{"code":"safety","message":"sample"}}""")]
    [InlineData(ProviderNames.Gemini, 400, """{"error":{"code":"prohibited_content","message":"sample"}}""")]
    [InlineData(ProviderNames.Gemini, 400, """{"error":{"code":"blocklist","message":"sample"}}""")]
    [InlineData(ProviderNames.Gemini, 400, """{"error":{"code":"image_safety","message":"sample"}}""")]
    [InlineData(ProviderNames.Gemini, 400, """{"error":{"code":"content_blocked","message":"sample"}}""")]
    [InlineData(ProviderNames.Gemini, 400, """{"error":{"code":"spii","message":"sample"}}""")]
    [InlineData(ProviderNames.OpenAi, 403, """{"error":{"code":"misalignment_policy_violation","message":"sample"}}""")]
    [InlineData(ProviderNames.OpenRouter, 403, """{"error":{"code":403,"message":"sample","metadata":{"error_type":"content_policy_violation"}}}""")]
    [InlineData(ProviderNames.OpenRouter, 403, """{"error":{"code":403,"message":"sample","metadata":{"error_type":"refusal","provider_name":"Sample"}}}""")]
    [InlineData(ProviderNames.OpenRouter, 403, """{"error":{"code":403,"message":"sample","metadata":{"reasons":["sample"],"flagged_input":"sample"}}}""")]
    [InlineData(ProviderNames.OpenRouter, 403, """{"error":{"code":403,"message":"sample","metadata":{"patterns":["sample"]}}}""")]
    [InlineData(ProviderNames.OpenRouter, 200, """{"id":"sample","error":{"code":403,"message":"sample","metadata":{"error_type":"refusal"}}}""")]
    public async Task A_request_that_a_content_filter_blocks_is_a_refusal(string provider, int status, string body)
    {
        await using var broker = await StartAsync(provider, new FakeResponse(status, body));

        var result = Ask();

        Assert.Equal((ExitCodes.ModelRefused, ""), (result.ExitCode, result.Output));
        Assert.Contains("this is not a no", result.Error);
        Assert.Single(broker.Forwarded);
        Assert.Empty(_client.Pauses);
    }

    [Theory]
    [InlineData(ProviderNames.OpenAi, 429, "credit_balance_exhausted", """{"error":{"message":"sample","type":"insufficient_quota","param":null,"code":"credit_balance_exhausted"}}""")]
    [InlineData(ProviderNames.OpenAi, 429, "organization_spend_limit_exceeded", """{"error":{"message":"sample","code":"organization_spend_limit_exceeded"}}""")]
    [InlineData(ProviderNames.OpenAi, 429, "project_spend_limit_exceeded", """{"error":{"message":"sample","code":"project_spend_limit_exceeded"}}""")]
    [InlineData(ProviderNames.OpenAi, 429, "api_key_spend_limit_exceeded", """{"error":{"message":"sample","code":"api_key_spend_limit_exceeded"}}""")]
    [InlineData(ProviderNames.OpenAi, 429, "organization_usage_limit_exceeded", """{"error":{"message":"sample","code":"organization_usage_limit_exceeded"}}""")]
    [InlineData(ProviderNames.OpenAi, 429, "insufficient_quota", """{"error":{"message":"sample","type":"insufficient_quota","code":"sample_new_code"}}""")]
    [InlineData(ProviderNames.VercelAiGateway, 429, "credit_balance_exhausted", """{"error":{"message":"sample","type":"insufficient_quota","code":"credit_balance_exhausted"}}""")]
    [InlineData(ProviderNames.VercelAiGateway, 402, "quota_for_entity_exceeded", """{"error":{"message":"sample","type":"quota_for_entity_exceeded"}}""")]
    [InlineData(ProviderNames.Gemini, 429, "quota_exceeded", """{"error":{"code":"quota_exceeded","message":"sample"}}""")]
    [InlineData(ProviderNames.Cloudflare, 429, "3036", """{"result":null,"success":false,"errors":[{"code":3036,"message":"sample"}],"messages":[]}""")]
    [InlineData(ProviderNames.OpenRouter, 403, "openrouter_key_limit", """{"error":{"code":403,"message":"sample","metadata":{"limit_source":"openrouter_key_limit"}}}""")]
    public async Task A_limit_that_only_the_user_can_lift_is_reported_at_once_with_its_code(
        string provider, int status, string code, string body)
    {
        await using var broker = await StartAsync(provider, new FakeResponse(status, body));

        var result = Ask();

        Assert.Equal((ExitCodes.UpstreamAuthRejected, ""), (result.ExitCode, result.Output));
        Assert.Contains(code, result.Error);
        Assert.Contains("Tell the user", result.Error);
        Assert.Single(broker.Forwarded);
        Assert.Empty(_client.Pauses);
    }

    [Theory]
    [InlineData(ProviderNames.OpenAi, "slow_down", """{"error":{"message":"sample","type":"rate_limit_error","code":"slow_down"}}""")]
    [InlineData(ProviderNames.VercelAiGateway, "rate_limit_exceeded", """{"error":{"message":"sample","type":"rate_limit_exceeded"}}""")]
    [InlineData(ProviderNames.Gemini, "rate_limit_exceeded", """{"error":{"code":"rate_limit_exceeded","message":"sample"}}""")]
    [InlineData(ProviderNames.Cloudflare, "3040", """{"success":false,"errors":[{"code":3040,"message":"sample"}]}""")]
    [InlineData(ProviderNames.OpenRouter, "rate_limit_exceeded", """{"error":{"code":429,"message":"sample","metadata":{"error_type":"rate_limit_exceeded"}}}""")]
    public async Task A_passing_limit_is_tried_again_and_then_reported_with_its_code(string provider, string code, string body)
    {
        await using var broker = await StartAsync(provider, new FakeResponse(429, body));

        var result = Ask();

        Assert.Equal((ExitCodes.UpstreamFailed, ""), (result.ExitCode, result.Output));
        Assert.Contains($"({code})", result.Error);
        Assert.Equal(4, broker.Forwarded.Count);
    }

    /// <summary>A text in the place of a code may hold anything, so it does not count as one. The body still shows it.</summary>
    [Theory]
    [InlineData("""{"error":{"code":"Sample text","message":"sample reason"}}""")]
    [InlineData("""{"error":{"code":"\ud800","message":"sample reason"}}""")]
    [InlineData("""{"error":{"code":{"a":1},"message":"sample reason"}}""")]
    [InlineData("""{"error":"sample reason"}""")]
    [InlineData("""["sample reason"]""")]
    [InlineData("sample reason")]
    public async Task A_limit_without_a_code_is_tried_again_and_shown_as_it_came(string body)
    {
        await using var broker = await StartAsync(ProviderNames.OpenAi, new FakeResponse(429, body));

        var result = Ask();

        Assert.Equal(ExitCodes.UpstreamFailed, result.ExitCode);
        Assert.StartsWith($"tdkd: openai answered with HTTP 429: {body}. The provider still limits the rate", result.Error);
        Assert.Equal(4, broker.Forwarded.Count);
    }

    [Theory]
    [InlineData("permission_denied")]
    [InlineData("authentication")]
    public async Task A_forbidden_request_that_no_filter_blocked_can_be_a_problem_of_the_key_or_of_the_model(string type)
    {
        var body = $$"""{"error":{"metadata":{"error_type":"{{type}}"},"code":403,"message":"sample reason"} }""";
        await using var broker = await StartAsync(ProviderNames.OpenRouter, new FakeResponse(403, body));

        var result = Ask();

        Assert.Equal(ExitCodes.UpstreamAuthRejected, result.ExitCode);
        Assert.StartsWith(
            $"tdkd: openrouter answered with HTTP 403 ({type}): {body}. The provider refuses this key or this model.", result.Error);
    }

    [Fact]
    public async Task A_blocked_request_is_shown_with_what_the_filter_says_about_it()
    {
        const string Body = """{"error":{"metadata":{"error_type":"refusal"},"message":"sample reason"}}""";
        await using var broker = await StartAsync(ProviderNames.OpenRouter, new FakeResponse(403, Body));

        Assert.StartsWith($"tdkd: openrouter answered with HTTP 403 (refusal): {Body}; the model or a content filter", Ask().Error);
    }

    [Theory]
    [InlineData(ProviderNames.OpenAi, 401, """{"error":{"code":"sample_unknown","message":"sample"}}""")]
    [InlineData(ProviderNames.OpenAi, 402, """{"error":{"code":"sample_unknown","type":"insufficient_quota"}}""")]
    [InlineData(ProviderNames.VercelAiGateway, 402, """{"error":{"code":"sample_unknown","type":"quota_for_entity_exceeded"}}""")]
    [InlineData(ProviderNames.Gemini, 403, """{"error":{"code":"sample_unknown","message":"sample"}}""")]
    [InlineData(ProviderNames.Cloudflare, 403, """{"errors":[{"code":12345678,"message":"sample"}]}""")]
    [InlineData(ProviderNames.OpenRouter, 403, """{"error":{"metadata":{"error_type":"sample_unknown","patterns":["sample"]}}}""")]
    [InlineData(ProviderNames.OpenRouter, 402, """{"error":{"metadata":{"error_type":"sample_unknown","limit_source":"sample_unknown"}}}""")]
    public async Task A_code_that_is_not_known_is_shown_for_a_credential_error_too(string provider, int status, string body)
    {
        await using var broker = await StartAsync(provider, new FakeResponse(status, body));

        var code = body.Contains("sample_unknown", StringComparison.Ordinal) ? "sample_unknown" : "12345678";
        Assert.StartsWith($"tdkd: {provider} answered with HTTP {status} ({code}): {body}", Ask().Error);
    }

    [Theory]
    [InlineData("""{"error":{"code":403,"message":"sample"}}""")]
    [InlineData("""{"errors":[{"code":403,"message":"sample"}]}""")]
    [InlineData("""{"error":{"code":"Sample_Code","message":"sample"}}""")]
    public async Task A_code_that_only_repeats_the_status_or_has_another_form_is_seen_in_the_body_alone(string body)
    {
        await using var broker = await StartAsync(ProviderNames.OpenAi, new FakeResponse(403, body));

        Assert.StartsWith($"tdkd: openai answered with HTTP 403: {body}. ", Ask().Error);
    }

    [Fact]
    public async Task A_provider_that_fails_after_it_accepted_the_request_is_an_upstream_failure_with_its_code()
    {
        await using var broker = await StartAsync(ProviderNames.OpenRouter, new FakeResponse(
            200, """{"id":"sample","error":{"code":502,"message":"sample","metadata":{"error_type":"provider_unavailable"}}}"""));

        var result = Ask();

        Assert.Equal(ExitCodes.UpstreamFailed, result.ExitCode);
        Assert.Contains("openrouter answered with HTTP 200 (provider_unavailable): {\"id\":\"sample\",\"error\":", result.Error);
        Assert.Single(broker.Forwarded);
    }

    /// <summary>The documentation of these providers shows no such answer, but a body that holds an error is one.</summary>
    [Theory]
    [InlineData(ProviderNames.OpenAi, ExitCodes.UpstreamFailed, """{"error":{"code":"sample_code","message":"sample"}}""")]
    [InlineData(ProviderNames.Cloudflare, ExitCodes.UpstreamFailed, """{"success":false,"errors":[{"code":3036,"message":"sample"}]}""")]
    [InlineData(ProviderNames.OpenAi, ExitCodes.ModelRefused, """{"error":{"code":"misalignment_policy_violation","message":"sample"}}""")]
    public async Task An_error_inside_a_successful_response_is_shown_as_it_came(string provider, int exitCode, string body)
    {
        await using var broker = await StartAsync(provider, new FakeResponse(200, body));

        var result = Ask();

        Assert.Equal((exitCode, ""), (result.ExitCode, result.Output));
        Assert.Contains($"{provider} answered with HTTP 200 (", result.Error);
        Assert.Contains($"): {body}", result.Error);
    }

    /// <summary>An agent could take the judgment from the message and use it, although it cannot be trusted.</summary>
    [Fact]
    public async Task A_judgment_that_contradicts_itself_is_not_shown()
    {
        await using var broker = await StartAsync(ProviderNames.TypeSafe, new FakeResponse(
            200, """{"answers":{"answer":{"type":"noul","noul":7.25}}}"""));

        var error = Ask().Error;

        Assert.Contains("typesafe answered with HTTP 200 but gave no usable answer: the answer has a probability outside", error);
        Assert.DoesNotContain("7.25", error);
    }

    private async Task<FakeBroker> StartAsync(string provider, FakeResponse response)
    {
        var broker = await FakeBroker.StartAsync(_client.UserSocket);
        broker.Status = FakeBroker.StatusWith(FakeBroker.ProfileWith("sample-dev", FakeBroker.Binding(provider)));
        broker.Forward = _ => response;
        return broker;
    }

    private ClientResult Ask() => _client.Run("is", "--question", "Is it?", "--profile", "sample-dev");
}
