using System.Text.Json;
using Tdkd.Broker.Daemon;
using Tdkd.Contracts.Protocol;
using Tdkd.TestSupport.Sockets;
using Tdkd.TestSupport.Upstream;
using Tdkd.Vault.Payload;

namespace Tdkd.Broker.Tests.Daemon;

/// <summary>What the audit log says about the model of a call and about the error of a provider.</summary>
public sealed class AuditedCallTests
{
    private const string FixedModelPath = "/client/v4/accounts/{account_id}/ai/run/@cf/cloudflare/clef-2";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_model_is_logged_with_and_without_a_list_of_allowed_models(bool hasList)
    {
        await using var upstream = await FakeUpstream.StartAsync();
        await using var world = new BrokerWorld();
        var broker = await world.UnlockAsync(world.Vault(world.ProfileFor(upstream.Origin, models: hasList ? ["sample/1"] : null)));

        await broker.ForwardAsync("""{"model":"sample/1"}""");
        var other = await broker.ForwardAsync("""{"model":"sample/2"}""");

        Assert.Equal(hasList ? BrokerErrorCodes.ModelNotAllowed : null, other.Error);
        Assert.Equal(["sample/1", "sample/2"], world.AuditEntries.Skip(1).Select(entry => Text(entry, "model")));
    }

    [Fact]
    public async Task The_model_is_logged_when_the_budget_refuses_the_call()
    {
        await using var upstream = await FakeUpstream.StartAsync();
        await using var world = new BrokerWorld();
        var broker = await world.UnlockAsync(world.Vault(world.ProfileFor(upstream.Origin, budget: new BudgetLimit(0, null))));

        var answer = await broker.ForwardAsync();

        Assert.Equal(BrokerErrorCodes.BudgetExhausted, answer.Error);
        Assert.Equal("sample-1", Text(world.AuditEntries[1], "model"));
        Assert.Empty(upstream.Requests);
    }

    [Fact]
    public async Task The_model_is_logged_when_the_provider_cannot_be_reached()
    {
        using var refused = new RefusedPort();
        await using var world = new BrokerWorld();
        var broker = await world.UnlockAsync(world.Vault(world.ProfileFor(refused.Origin)));

        var answer = await broker.ForwardAsync();

        Assert.Equal(BrokerErrorCodes.UpstreamUnreachable, answer.Error);
        Assert.Equal("sample-1", Text(world.AuditEntries[1], "model"));
    }

    /// <summary>The budget and the list refuse the calls, so nothing is sent to the real provider.</summary>
    [Fact]
    public async Task A_route_with_a_model_in_its_path_is_logged_with_that_model()
    {
        await using var world = new BrokerWorld();
        var broker = await world.UnlockAsync(
            world.Vault(ProfileWithFixedModel("sample-dev", null), ProfileWithFixedModel("sample-work", ["sample-1"])),
            new UnlockOptions([], true, []),
            adjust: environment => environment with { SystemRoots = () => [] });

        var overBudget = await ForwardAsync("sample-dev");
        var notAllowed = await ForwardAsync("sample-work");

        Assert.Equal((BrokerErrorCodes.BudgetExhausted, BrokerErrorCodes.ModelNotAllowed), (overBudget.Error, notAllowed.Error));
        Assert.All(world.AuditEntries.Skip(1), entry => Assert.Equal("@cf/cloudflare/clef-2", Text(entry, "model")));

        Task<BrokerAnswer> ForwardAsync(string profile) => broker.ForwardAsync(
            """{"model":"sample-1","state":"sample"}""", profile, "cloudflare", path: FixedModelPath);

        VaultProfile ProfileWithFixedModel(string name, List<string>? models)
        {
            var profile = new VaultProfile { Name = name };
            profile.Bindings.Add(new VaultBinding
            {
                Name = "cloudflare",
                AccountId = "sample",
                Key = new StoredKey(world.Key.Bytes, "sk-sample-…0000"),
                AllowedModels = models,
                Budget = new BudgetLimit(0, null),
            });
            return profile;
        }
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("")]
    [InlineData("""{"state":"sample"}""")]
    [InlineData("""{"model":"sample-1","model":"sample-2"}""")]
    [InlineData("""{"model":["sample-1"]}""")]
    [InlineData("""{"model":""}""")]
    [InlineData("""{"model":"free text of a caller"}""")]
    [InlineData("""{"model":"sample\n1"}""")]
    [InlineData("""{"model":"sämple"}""")]
    [InlineData("""{"model":"\ud800"}""")]
    public async Task Without_one_valid_model_id_the_field_is_absent_and_the_call_goes_on(string body)
    {
        await using var upstream = await FakeUpstream.StartAsync();
        await using var world = new BrokerWorld();
        var broker = await world.UnlockAsync(world.Vault(world.ProfileFor(upstream.Origin)));

        var answer = await broker.ForwardAsync(body);

        Assert.Equal((200, body), (answer.Status, Assert.Single(upstream.Requests).BodyText));
        Assert.Null(Text(world.AuditEntries[1], "model"));
    }

    [Fact]
    public async Task A_model_id_that_is_too_long_is_not_logged_when_it_is_refused_either()
    {
        await using var upstream = await FakeUpstream.StartAsync();
        await using var world = new BrokerWorld();
        var broker = await world.UnlockAsync(world.Vault(world.ProfileFor(upstream.Origin, models: ["sample-1"])));

        var answer = await broker.ForwardAsync($$"""{"model":"{{new string('m', 201)}}"}""");

        Assert.Equal(BrokerErrorCodes.ModelNotAllowed, answer.Error);
        Assert.Null(Text(world.AuditEntries[1], "model"));
    }

    [Fact]
    public async Task A_call_without_a_body_has_no_model()
    {
        await using var upstream = await FakeUpstream.StartAsync();
        await using var world = new BrokerWorld();
        var broker = await world.UnlockAsync(world.Vault(world.ProfileFor(upstream.Origin)));

        await broker.ForwardAsync("", method: "GET", path: "/v1/models");
        await broker.ForwardAsync(method: "GET", path: "/v1/models");

        Assert.All(world.AuditEntries.Skip(1), entry => Assert.Null(Text(entry, "model")));
    }

    [Theory]
    [InlineData(403, """{"error":{"code":403,"type":"permission_denied","message":"free text"}}""", "permission_denied")]
    [InlineData(429, """{"error":{"code":429,"metadata":{"limit_source":"key_limit","raw":"free text"}}}""", "key_limit")]
    [InlineData(400, """{"success":false,"errors":[{"code":7003,"message":"free text"}]}""", "7003")]
    [InlineData(403, """{"error":{"code":"free text","type":"free text"}}""", null)]
    [InlineData(403, """{"error":{"code":"sample_code","\ud800 a name that is long enough":1}}""", "sample_code")]
    [InlineData(500, "free text", null)]
    [InlineData(200, """{"error":{"code":"sample_code"}}""", "sample_code")]
    [InlineData(200, """{"answers":{},"error":null}""", null)]
    public async Task Only_the_code_of_an_error_is_logged(int status, string body, string? code)
    {
        await using var upstream = await FakeUpstream.StartAsync();
        upstream.Respond = _ => new FakeResponse(status, body);
        await using var world = new BrokerWorld();
        var broker = await world.UnlockAsync(world.Vault(world.ProfileFor(upstream.Origin)));

        var answer = await broker.ForwardAsync();

        Assert.Equal((status, null, body), (answer.Status, answer.Error, answer.Body));
        var entry = world.AuditEntries[1];
        Assert.Equal((status, code), (entry.GetProperty("upstream_status").GetInt32(), Text(entry, "provider_code")));
        Assert.DoesNotContain("free text", world.AuditText);
    }

    [Theory]
    [InlineData("KEY")]
    [InlineData("ESCAPED")]
    public async Task An_answer_with_the_whole_key_is_withheld_and_leaves_no_code(string form)
    {
        await using var upstream = await FakeUpstream.StartAsync();
        await using var world = new BrokerWorld();
        var repeated = form == "KEY" ? world.Key.Value : world.Key.Value.Replace("-", "\\u002d", StringComparison.Ordinal);
        upstream.Respond = _ => new FakeResponse(403, $$$"""{"error":{"type":"permission_denied","message":"{{{repeated}}}"}}""");
        var broker = await world.UnlockAsync(world.Vault(world.ProfileFor(upstream.Origin)));

        var answer = await broker.ForwardAsync();

        Assert.Equal((502, BrokerErrorCodes.UpstreamResponseWithheld), (answer.Status, answer.Error));
        var entry = world.AuditEntries[1];
        Assert.Equal(("sample-1", null), (Text(entry, "model"), Text(entry, "provider_code")));
        Assert.Equal(403, entry.GetProperty("upstream_status").GetInt32());
        Assert.False(world.Key.IsIn(answer.Everything + world.AuditText), "The key is in the answer or the log");
    }

    private static string? Text(JsonElement entry, string property) =>
        entry.TryGetProperty(property, out var value) ? value.GetString() : null;
}
