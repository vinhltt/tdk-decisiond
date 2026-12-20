using Tdkd.Broker.Daemon;
using Tdkd.Contracts.Protocol;
using Tdkd.Contracts.Upstream;
using Tdkd.TestSupport.Upstream;
using Tdkd.Vault.Payload;

namespace Tdkd.Broker.Tests.Daemon;

/// <summary>With a list of allowed models, a body must not be able to name another model in any way.</summary>
public sealed class ModelListTests
{
    private const string Cloudflare = "/client/v4/accounts/{account_id}/ai/run/@cf/cloudflare/clef-2";

    public ModelListTests() => BrokerWorld.RequireSystem();

    [Theory]
    [InlineData("""{"model":"sample-1","state":{"models":["sample-2"]},"questions":{"answer":{"type":"noul"}}}""", true)]
    [InlineData("""{"model":"sample-1","st\u0061te":"x"}""", true)]
    [InlineData("""{"model":"sample-1","state":"\ud800"}""", true)]
    [InlineData("""{"model":"sample-1","models":["sample-2"]}""", false)]
    [InlineData("""{"models":["sample-2"],"model":"sample-1"}""", false)]
    [InlineData("""{"model":"sample-1","mod\u0065ls":["sample-2"]}""", false)]
    [InlineData("""{"model":"sample-1","State":"x"}""", false)]
    [InlineData("""{"model":"sample-1","input":"x"}""", false)]
    [InlineData("""{"model":"sample-1","sample":null}""", false)]
    [InlineData("""{"model":"sample-1","":1}""", false)]
    [InlineData("""{"model":"\ud800"}""", false)]
    [InlineData("""{"\ud800":1,"model":"sample-1"}""", false)]
    [InlineData("""{"model":"sample-1","\udc00":1}""", false)]
    public async Task A_body_with_anything_unknown_at_its_top_is_refused_and_recorded(string body, bool allowed)
    {
        await using var upstream = await FakeUpstream.StartAsync();
        await using var world = new BrokerWorld();
        var broker = await world.UnlockAsync(world.Vault(world.ProfileFor(upstream.Origin, models: ["sample-1"])));

        var answer = await broker.ForwardAsync(body);

        Assert.Equal(
            allowed ? (200, null) : (403, BrokerErrorCodes.ModelNotAllowed), (answer.Status, answer.Error));
        Assert.Equal(allowed ? 1 : 0, upstream.Requests.Count);
        Assert.Equal(["started", "forward"], world.AuditEntries.Select(entry => entry.GetProperty("event").GetString()));
        Assert.Equal(!allowed, world.AuditEntries[1].TryGetProperty("error", out _));
    }

    [Fact]
    public async Task Without_a_list_every_field_is_passed_on()
    {
        await using var upstream = await FakeUpstream.StartAsync();
        await using var world = new BrokerWorld();
        var broker = await world.UnlockAsync(world.Vault(world.ProfileFor(upstream.Origin)));

        var answer = await broker.ForwardAsync("""{"model":"sample-1","models":["sample-2"],"\ud800":1}""");

        Assert.Equal((200, 1), (answer.Status, upstream.Requests.Count));
    }

    /// <summary>The path of this provider names the model, but a fallback list would still be in the body.</summary>
    [Theory]
    [InlineData("""{"model":"clef-2","state":"x","questions":{}}""", BrokerErrorCodes.BudgetExhausted)]
    [InlineData("""{"model":"clef-2","state":"x","questions":{},"models":["sample-2"]}""", BrokerErrorCodes.ModelNotAllowed)]
    public async Task A_route_that_names_the_model_itself_has_the_same_rule(string body, string error)
    {
        using var authority = new TestCertificateAuthority();
        using var certificate = authority.IssueServerCertificate();
        await using var world = new BrokerWorld();
        var profile = new VaultProfile { Name = BrokerWorld.Profile };
        profile.Bindings.Add(new VaultBinding
        {
            Name = ProviderNames.Cloudflare,
            Key = new StoredKey(world.Key.Bytes, "sk-sample-…0000"),
            AccountId = "sample",
            AllowedModels = ["@cf/cloudflare/clef-2"],

            // Nothing is sent: the model is checked first and the budget second.
            Budget = new BudgetLimit(0, null),
        });
        var broker = await world.UnlockAsync(
            world.Vault(profile), adjust: environment => environment with { SystemRoots = () => [certificate] });

        Assert.Equal(error, (await broker.ForwardAsync(body, binding: ProviderNames.Cloudflare, path: Cloudflare)).Error);
    }
}
