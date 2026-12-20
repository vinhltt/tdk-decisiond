using Tdkd.Client.Tests.Transport;
using Tdkd.Contracts;
using Tdkd.Contracts.Upstream;
using Tdkd.TestSupport.Upstream;

namespace Tdkd.Client.Tests.Providers;

/// <summary>Cloudflare cuts a text that is too long for a Clef model without an error, so the client has to refuse it.</summary>
public sealed class ClefStateLimitTests : IDisposable
{
    private readonly ClientHarness _client = new();

    public void Dispose() => _client.Dispose();

    [Theory]
    [InlineData(ProviderNames.Cloudflare, null, "x", 66_000)]
    [InlineData(ProviderNames.Cloudflare, null, "đ", 33_000)]
    [InlineData(ProviderNames.OpenRouter, "cloudflare/clef-2", "x", 66_000)]
    [InlineData(ProviderNames.OpenRouter, "cloudflare/clef-omni", "x", 66_000)]
    [InlineData(ProviderNames.OpenRouter, "cloudflare/clef", "x", 2_500)]
    [InlineData(ProviderNames.OpenRouter, "cloudflare/clef-flash", "x", 2_500)]
    [InlineData(ProviderNames.OpenRouter, "cloudflare/clef-flash:free", "x", 2_500)]
    [InlineData(ProviderNames.OpenRouter, "~cloudflare/clef-latest", "x", 2_500)]
    public async Task A_state_that_may_be_cut_is_refused_before_it_is_sent(
        string provider, string? model, string character, int count)
    {
        await using var broker = await StartAsync(provider);

        var result = Ask(model, string.Concat(Enumerable.Repeat(character, count)));

        Assert.Equal((ExitCodes.InvalidUsage, ""), (result.ExitCode, result.Output));
        Assert.Contains("Shorten the state", result.Error);
        Assert.Matches("at most [0-9]+ bytes", result.Error);
        Assert.Empty(broker.Forwarded);
    }

    [Theory]
    [InlineData(ProviderNames.Cloudflare, null, 60_000)]
    [InlineData(ProviderNames.OpenRouter, "cloudflare/clef-2", 60_000)]
    [InlineData(ProviderNames.OpenRouter, "cloudflare/clef-flash", 1_500)]
    [InlineData(ProviderNames.OpenRouter, null, 200_000)]
    [InlineData(ProviderNames.Gemini, null, 200_000)]
    public async Task A_state_that_fits_or_that_the_provider_would_reject_by_itself_is_sent(
        string provider, string? model, int length)
    {
        await using var broker = await StartAsync(provider);

        Assert.Equal(ExitCodes.Success, Ask(model, new string('x', length)).ExitCode);

        Assert.Single(broker.Forwarded);
    }

    [Fact]
    public async Task The_question_and_the_options_take_their_part_of_the_window()
    {
        await using var broker = await StartAsync(ProviderNames.Cloudflare);
        ClientHarness.WriteFile(_client.PathOf("state.txt"), new string('x', 42_000));

        var result = _client.Run(
            "choose", "--question", new string('q', 15_000), "--option", new string('a', 8_000), "--option", "b",
            "--state-file", _client.PathOf("state.txt"), "--profile", "sample-dev");

        Assert.Equal(ExitCodes.InvalidUsage, result.ExitCode);
        Assert.Empty(broker.Forwarded);
    }

    [Fact]
    public async Task An_answer_to_a_state_that_OpenRouter_reports_as_cut_is_not_used()
    {
        await using var broker = await StartAsync(ProviderNames.OpenRouter);
        broker.Forward = _ => new FakeResponse(
            200, """{"truncated":true,"answers":{"answer":{"type":"noul","noul":0.9}}}""");

        var result = Ask("sample/model", "sample");

        Assert.Equal((ExitCodes.UpstreamFailed, ""), (result.ExitCode, result.Output));
        Assert.Contains("Shorten the state", result.Error);
        Assert.Single(broker.Forwarded);
    }

    private async Task<FakeBroker> StartAsync(string provider)
    {
        var broker = await FakeBroker.StartAsync(_client.UserSocket);
        broker.Status = FakeBroker.StatusWith(FakeBroker.ProfileWith("sample-dev", FakeBroker.Binding(provider)));
        return broker;
    }

    private ClientResult Ask(string? model, string state)
    {
        ClientHarness.WriteFile(_client.PathOf("state.txt"), state);
        string[] choice = model is null ? [] : ["--model", model];
        return _client.Run(
            ["is", "--question", "Sample?", "--state-file", _client.PathOf("state.txt"), "--profile", "sample-dev", .. choice]);
    }
}
