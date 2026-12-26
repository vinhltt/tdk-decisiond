using System.Text.Json;
using Tdkd.Contracts;
using Tdkd.Contracts.Protocol;
using Tdkd.E2E.Tests.Support;
using Tdkd.TestSupport;
using Tdkd.TestSupport.Upstream;

namespace Tdkd.E2E.Tests.ModelOrder;

/// <summary>A profile with a list of models: the next one is asked when the one before it gives no answer.</summary>
public class FallbackTests
{
    private const string SecondEndpoint = "sample-gw-2";
    private const string FirstModel = "sample-model-1";
    private const string SecondModel = "sample-model-2";

    private const string Forbidden =
        """{"error":{"code":403,"message":"This model is closed to you","metadata":{"error_type":"permission_denied"}}}""";

    [Fact]
    public async Task A_model_the_provider_refuses_is_followed_by_the_next_one_of_the_same_provider()
    {
        await using var upstream = await SystemOne.StartAsync();
        upstream.Respond = request => ModelIn(request) == FirstModel ? new FakeResponse(403, Forbidden) : SystemOne.Noul();
        await using var user = new BrokerSandbox();
        var key = await user.SetUpWithEndpointAsync(upstream.Origin);
        await SetModelsAsync(user, $"{BrokerSandbox.Endpoint}/{FirstModel}", $"{BrokerSandbox.Endpoint}/{SecondModel}");
        await user.UnlockAsync();

        var answer = await user.AskAsync();

        Assert.True(answer.ExitCode == ExitCodes.Success, answer.StandardError);
        Assert.Contains("This model is closed to you", answer.StandardError);
        var skipped = Assert.Single(JsonDocument.Parse(answer.StandardOutput).RootElement.GetProperty("fallback_from").EnumerateArray());
        Assert.Equal(
            (BrokerSandbox.Endpoint, FirstModel, "forbidden", 403),
            (TextOf(skipped, "provider"), TextOf(skipped, "model"), TextOf(skipped, "reason"), skipped.GetProperty("status").GetInt32()));

        // The log tells which model was refused and with which code, but not what the provider wrote about it.
        var calls = CallsIn(user);
        Assert.Equal([FirstModel, SecondModel], calls.Select(call => TextOf(call, "model")));
        Assert.Equal(["permission_denied", null], calls.Select(call => TextOf(call, "provider_code")));
        Assert.DoesNotContain("closed to you", SharedFile.ReadAllText(user.AuditLog));
        user.AssertNothingLeaked(key);
    }

    [Fact]
    public async Task The_next_provider_gets_the_question_in_its_own_format_and_with_its_own_key()
    {
        await using var upstream = await SystemOne.StartAsync();
        upstream.Respond = _ => new FakeResponse(500, "{}");
        await using var other = await FakeUpstream.StartAsync();
        other.Respond = _ => new FakeResponse(
            200, """{"model":"sample-model-2","answers":[{"name":"answer","type":"predicate","probability":0.8}]}""");
        await using var user = new BrokerSandbox();
        var key = await user.SetUpWithEndpointAsync(upstream.Origin);
        var otherKey = await user.AddEndpointAsync(
            BrokerSandbox.Profile, SecondEndpoint, other.Origin, format: "openai-decisions");
        await SetModelsAsync(user, $"{BrokerSandbox.Endpoint}/{FirstModel}", $"{SecondEndpoint}/{SecondModel}");
        await user.UnlockAsync();

        var answer = await user.AskAsync();

        Assert.True(answer.ExitCode == ExitCodes.Success, answer.StandardError);
        Assert.Equal(SecondEndpoint, TextOf(JsonDocument.Parse(answer.StandardOutput).RootElement, "provider"));
        Assert.Equal($"Bearer {key.Value}", Assert.Single(upstream.Requests).Headers["Authorization"]);
        var request = Assert.Single(other.Requests);
        Assert.Equal(("/v1/decisions", $"Bearer {otherKey.Value}"), (request.Target, request.Headers["Authorization"]));
        Assert.True(JsonDocument.Parse(request.BodyText).RootElement.TryGetProperty("input", out _));
        user.AssertNothingLeaked(key, otherKey);
    }

    [Fact]
    public async Task A_used_up_budget_moves_on_to_another_provider_and_not_to_another_model_of_the_same_one()
    {
        await using var upstream = await SystemOne.StartAsync();
        await using var other = await SystemOne.StartAsync();
        await using var user = new BrokerSandbox();
        await user.SetUpWithEndpointAsync(upstream.Origin);
        await user.AddEndpointAsync(BrokerSandbox.Profile, SecondEndpoint, other.Origin);
        await user.RunVaultCommandAsync(
            ["budget", "set", "--profile", BrokerSandbox.Profile, "--provider", BrokerSandbox.Endpoint, "--requests-per-day", "0"]);
        await SetModelsAsync(
            user, $"{BrokerSandbox.Endpoint}/{FirstModel}", $"{BrokerSandbox.Endpoint}/{SecondModel}", $"{SecondEndpoint}/{FirstModel}");
        await user.UnlockAsync();

        var answer = await user.AskAsync();
        var alone = await user.AskAsync("--no-fallback");

        Assert.True(answer.ExitCode == ExitCodes.Success, answer.StandardError);
        Assert.Equal(
            ["budget", "same_provider"],
            JsonDocument.Parse(answer.StandardOutput).RootElement.GetProperty("fallback_from").EnumerateArray()
                .Select(entry => TextOf(entry, "reason")));
        Assert.Equal(ExitCodes.BudgetExhausted, alone.ExitCode);
        Assert.Empty(upstream.Requests);
        Assert.Single(other.Requests);
    }

    [Fact]
    public async Task An_answer_that_repeats_the_key_ends_the_list()
    {
        await using var upstream = await FakeUpstream.StartAsync();
        upstream.Respond = request => new FakeResponse(
            403, JsonSerializer.Serialize(new { error = new { message = request.Headers["Authorization"] } }));
        await using var other = await SystemOne.StartAsync();
        await using var user = new BrokerSandbox();
        var key = await user.SetUpWithEndpointAsync(upstream.Origin);
        await user.AddEndpointAsync(BrokerSandbox.Profile, SecondEndpoint, other.Origin);
        await SetModelsAsync(user, $"{BrokerSandbox.Endpoint}/{FirstModel}", $"{SecondEndpoint}/{FirstModel}");
        await user.UnlockAsync();

        var answer = await user.AskAsync();

        Assert.Equal((ExitCodes.UpstreamFailed, ""), (answer.ExitCode, answer.StandardOutput));
        Assert.Contains(BrokerErrorCodes.UpstreamResponseWithheld, answer.StandardError);
        Assert.Equal(FirstModel, TextOf(Assert.Single(CallsIn(user)), "model"));
        Assert.Empty(other.Requests);
        user.AssertNothingLeaked(key);
    }

    [Fact]
    public async Task The_list_goes_with_its_profile()
    {
        await using var user = new BrokerSandbox(neverUnlocks: true);
        await user.SetUpAsync();
        await user.AddProfileAsync(BrokerSandbox.Profile);
        await SetModelsAsync(user, $"openrouter/{FirstModel}");
        Assert.Contains(FirstModel, await File.ReadAllTextAsync(user.ConfigFile, TestContext.Current.CancellationToken));

        await user.RunVaultCommandAsync(
            ["profile", "rm", BrokerSandbox.Profile],
            TestSupport.Pty.PtyStep.TypeText($"Remove profile {BrokerSandbox.Profile}? [y/N] ", "y\n"));

        Assert.DoesNotContain(FirstModel, await File.ReadAllTextAsync(user.ConfigFile, TestContext.Current.CancellationToken));
    }

    private static async Task SetModelsAsync(BrokerSandbox user, params string[] models) => BrokerSandbox.AssertSuccess(
        await user.RunBrokerAsync(["profile", "set-models", BrokerSandbox.Profile, .. models], []), "profile set-models");

    private static IReadOnlyList<JsonElement> CallsIn(BrokerSandbox user) =>
    [
        .. SharedFile.ReadLines(user.AuditLog).Select(line => JsonDocument.Parse(line).RootElement)
            .Where(entry => TextOf(entry, "event") == "forward"),
    ];

    private static string? ModelIn(RecordedRequest request) => TextOf(JsonDocument.Parse(request.BodyText).RootElement, "model");

    private static string? TextOf(JsonElement entry, string name) =>
        entry.TryGetProperty(name, out var value) ? value.GetString() : null;
}
