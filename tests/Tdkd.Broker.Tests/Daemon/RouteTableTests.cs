using Tdkd.Broker.Daemon;
using Tdkd.Contracts.Protocol;
using Tdkd.Contracts.Upstream;
using Tdkd.TestSupport;
using Tdkd.Vault;
using Tdkd.Vault.Payload;

namespace Tdkd.Broker.Tests.Daemon;

public class RouteTableTests
{
    private const string Profile = "sample-dev";
    private const string Account = "0123456789abcdef0123456789abcdef";
    private const string CloudflarePath = "/client/v4/accounts/{account_id}/ai/run/@cf/cloudflare/clef-2";

    [Theory]
    [InlineData("typesafe", "POST", "/v1/systemone", "https://api.typesafe.ai/v1/systemone")]
    [InlineData("typesafe", "GET", "/v1/models", "https://api.typesafe.ai/v1/models")]
    [InlineData("openrouter", "POST", "/api/v1/decisions", "https://openrouter.ai/api/v1/decisions")]
    [InlineData("openai", "POST", "/v1/decisions", "https://api.openai.com/v1/decisions")]
    [InlineData("gemini", "POST", "/v1beta/decisions", "https://generativelanguage.googleapis.com/v1beta/decisions")]
    [InlineData("vercel-ai-gateway", "POST", "/v1/decisions", "https://ai-gateway.vercel.sh/v1/decisions")]
    [InlineData("cloudflare", "POST", CloudflarePath,
        "https://api.cloudflare.com/client/v4/accounts/" + Account + "/ai/run/@cf/cloudflare/clef-2")]
    public void A_listed_route_leads_to_its_fixed_address(string binding, string method, string path, string target)
    {
        var match = BuiltInTable().Find(Profile, binding, method, path);

        Assert.Null(match.Error);
        Assert.Equal(target, match.Route!.Target.AbsoluteUri);
        Assert.Equal(path, match.Route.TemplatePath);
    }

    [Theory]
    [InlineData("POST", "/api/v1/decisions/")]
    [InlineData("POST", "//api/v1/decisions")]
    [InlineData("POST", "/api//v1/decisions")]
    [InlineData("POST", "/api/v1/./decisions")]
    [InlineData("POST", "/api/v1/sample/../decisions")]
    [InlineData("POST", "/api/v1/../v1/decisions")]
    [InlineData("POST", "/api/v1/decision%73")]
    [InlineData("POST", "/api/v1%2Fdecisions")]
    [InlineData("POST", "/api/v1/%2e%2e/v1/decisions")]
    [InlineData("POST", "/API/v1/decisions")]
    [InlineData("POST", "/api/v1/Decisions")]
    [InlineData("POST", "/api/v1/decisions?sample=1")]
    [InlineData("POST", "/api/v1/decisions#sample")]
    [InlineData("POST", "/api/v1/decisions ")]
    [InlineData("POST", " /api/v1/decisions")]
    [InlineData("POST", "api/v1/decisions")]
    [InlineData("POST", "")]
    [InlineData("POST", "/api/alpha/decisions")]
    [InlineData("POST", "/api/v1/key")]
    [InlineData("POST", "https://openrouter.ai/api/v1/decisions")]
    [InlineData("POST", "https://sample.example/api/v1/decisions")]
    [InlineData("POST", "//sample.example/api/v1/decisions")]
    [InlineData("POST", "/api/v1/decisions@sample.example")]
    [InlineData("post", "/api/v1/decisions")]
    [InlineData("Post", "/api/v1/decisions")]
    [InlineData("GET", "/api/v1/decisions")]
    [InlineData("PUT", "/api/v1/decisions")]
    [InlineData("DELETE", "/api/v1/decisions")]
    [InlineData("POST ", "/api/v1/decisions")]
    public void Anything_but_the_exact_method_and_path_is_refused(string method, string path)
    {
        var match = BuiltInTable().Find(Profile, "openrouter", method, path);

        Assert.Equal(BrokerErrorCodes.RouteNotAllowed, match.Error);
        Assert.Null(match.Route);
    }

    [Fact]
    public void The_client_cannot_name_the_account_itself()
    {
        var table = BuiltInTable();

        var resolved = CloudflarePath.Replace(RouteTemplate.AccountIdPlaceholder, Account);
        var other = CloudflarePath.Replace(RouteTemplate.AccountIdPlaceholder, "ffffffffffffffffffffffffffffffff");

        Assert.Equal(BrokerErrorCodes.RouteNotAllowed, table.Find(Profile, "cloudflare", "POST", resolved).Error);
        Assert.Equal(BrokerErrorCodes.RouteNotAllowed, table.Find(Profile, "cloudflare", "POST", other).Error);
        Assert.Equal("@cf/cloudflare/clef-2", table.Find(Profile, "cloudflare", "POST", CloudflarePath).Route!.FixedModel);
    }

    [Fact]
    public void A_route_of_one_provider_is_not_open_on_another()
    {
        var table = BuiltInTable();

        Assert.Equal(BrokerErrorCodes.RouteNotAllowed, table.Find(Profile, "openai", "POST", "/api/v1/decisions").Error);
        Assert.Equal(BrokerErrorCodes.RouteNotAllowed, table.Find(Profile, "openrouter", "POST", "/v1/decisions").Error);
    }

    [Fact]
    public void A_profile_that_was_not_unlocked_differs_from_one_that_does_not_exist()
    {
        var payload = Payload(Binding("openrouter"));
        payload.Profiles.Add(new VaultProfile { Name = "sample-work" });
        var table = RouteTable.Freeze(payload, [Profile]);

        var locked = table.Find("sample-work", "openrouter", "POST", "/api/v1/decisions");
        var missing = table.Find("sample", "openrouter", "POST", "/api/v1/decisions");
        var wrongCase = table.Find("Sample-Dev", "openrouter", "POST", "/api/v1/decisions");

        Assert.Equal((BrokerErrorCodes.ProfileNotUnlocked, "sample-work"), (locked.Error, locked.Profile));
        Assert.Equal((BrokerErrorCodes.ProfileNotFound, null), (missing.Error, missing.Profile));
        Assert.Equal(BrokerErrorCodes.ProfileNotFound, wrongCase.Error);
        Assert.Equal(BrokerErrorCodes.BindingNotFound, table.Find(Profile, "openai", "POST", "/v1/decisions").Error);
        Assert.Equal(BrokerErrorCodes.BindingNotFound, table.Find(Profile, "OpenRouter", "POST", "/api/v1/decisions").Error);
    }

    [Fact]
    public void A_declared_endpoint_gets_only_the_routes_of_its_format()
    {
        var endpoint = Endpoint("sample-gw", "https://sample.example:8443", WireFormat.OpenAiDecisions);
        var table = RouteTable.Freeze(Payload(endpoint), [Profile]);

        var match = table.Find(Profile, "sample-gw", "POST", "/v1/decisions");

        Assert.Equal("https://sample.example:8443/v1/decisions", match.Route!.Target.AbsoluteUri);
        Assert.Equal(BrokerErrorCodes.RouteNotAllowed, table.Find(Profile, "sample-gw", "POST", "/v1/systemone").Error);
        Assert.Equal(BindingKind.Endpoint, match.Binding!.Kind);
    }

    [Fact]
    public void The_table_does_not_follow_later_changes_of_the_vault()
    {
        var binding = Binding("openrouter");
        binding.AllowedModels = ["sample-1"];
        var payload = Payload(binding);
        var table = RouteTable.Freeze(payload, [Profile]);

        binding.AllowedModels.Add("sample-2");
        binding.Budget = new BudgetLimit(1, 1);
        payload.Profiles[0].Bindings.Add(Binding("openai"));
        payload.Dispose();

        var frozen = table.Find(Profile, "openrouter", "POST", "/api/v1/decisions").Binding!;
        Assert.Equal(["sample-1"], frozen.AllowedModels);
        Assert.Equal(BudgetLimit.None, frozen.Budget);
        Assert.Equal(BrokerErrorCodes.BindingNotFound, table.Find(Profile, "openai", "POST", "/v1/decisions").Error);
    }

    [Fact]
    public void An_empty_model_list_allows_no_model_and_a_missing_one_allows_all()
    {
        var none = Binding("openrouter");
        none.AllowedModels = [];
        var any = Binding("openai");
        var table = RouteTable.Freeze(Payload(none, any), [Profile]);

        Assert.False(table.Find(Profile, "openrouter", "POST", "/api/v1/decisions").Binding!.AllowsModel("sample-1"));
        Assert.True(table.Find(Profile, "openai", "POST", "/v1/decisions").Binding!.AllowsModel("sample-1"));
    }

    public static TheoryData<string, Func<VaultBinding>> BrokenBindings => new()
    {
        { "cloudflare without an account", () => Binding("cloudflare") },
        { "cloudflare with an account that changes the path", () => Binding("cloudflare", "sample/../../x") },
        { "provider without a key", () => new VaultBinding { Name = "openrouter" } },
        { "provider with an address of its own", () => Endpoint("openrouter", "https://sample.example", WireFormat.SystemOne) },
        { "provider name in another case", () => Endpoint("OpenRouter", "https://sample.example", WireFormat.SystemOne) },
        { "unknown name without an address", () => Binding("sample-gw") },
        { "header that frames the request", () => Endpoint("sample-gw", "https://sample.example", WireFormat.SystemOne, "Host") },
        { "header with a line break", () => Endpoint("sample-gw", "https://sample.example", WireFormat.SystemOne, "X-Key\r\nX-Other") },
        { "header of the broker protocol", () => Endpoint("sample-gw", "https://sample.example", WireFormat.SystemOne, "X-Tdkd-Error") },
    };

    [Theory]
    [MemberData(nameof(BrokenBindings), DisableDiscoveryEnumeration = true)]
    public void A_binding_that_cannot_become_fixed_routes_stops_unlock(string what, Func<VaultBinding> binding)
    {
        var exception = Assert.Throws<VaultException>(() => RouteTable.Freeze(Payload(binding()), [Profile]));

        Assert.True(exception.Error == VaultError.Corrupted, what);
    }

    [Theory]
    [InlineData("http://localhost:8080", true, false)]
    [InlineData("http://LOCALHOST:8080", true, false)]
    [InlineData("http://localhost:8080", false, true)]
    [InlineData("http://127.0.0.1:8080", true, true)]
    [InlineData("http://[::1]:8080", true, true)]
    [InlineData("https://localhost:8080", true, true)]
    public void A_key_goes_over_http_only_to_an_address_written_as_a_number(string origin, bool hasKey, bool isAccepted)
    {
        var binding = Endpoint("sample-gw", origin, WireFormat.SystemOne);
        binding.Key = hasKey ? binding.Key : null;

        if (isAccepted)
        {
            Assert.Single(RouteTable.Freeze(Payload(binding), [Profile]).Bindings);
            return;
        }

        var refused = Assert.Throws<VaultException>(() => RouteTable.Freeze(Payload(binding), [Profile]));
        Assert.Equal(VaultError.Corrupted, refused.Error);
        Assert.Contains("sample-gw of profile sample-dev", refused.Message);
        Assert.Contains("http://127.0.0.1:8080 or http://[::1]:8080", refused.Message);
    }

    [Fact]
    public void Unlocking_a_profile_the_vault_does_not_have_is_refused()
    {
        var exception = Assert.Throws<VaultException>(() => RouteTable.Freeze(Payload(), ["sample-work"]));

        Assert.Equal(VaultError.NotFound, exception.Error);
    }

    private static RouteTable BuiltInTable() => RouteTable.Freeze(
        Payload([.. ProviderNames.All.Select(name => Binding(name, name == ProviderNames.Cloudflare ? Account : null))]),
        [Profile]);

    private static VaultPayload Payload(params VaultBinding[] bindings)
    {
        var profile = new VaultProfile { Name = Profile };
        profile.Bindings.AddRange(bindings);
        var payload = new VaultPayload();
        payload.Profiles.Add(profile);
        return payload;
    }

    private static VaultBinding Binding(string name, string? accountId = null) => new()
    {
        Name = name,
        Key = name == "sample-gw" ? null : new StoredKey(SentinelKey.Create().Bytes, "sk-sample-…0000"),
        AccountId = accountId,
    };

    private static VaultBinding Endpoint(string name, string origin, WireFormat format, string header = "x-api-key") => new()
    {
        Name = name,
        Endpoint = new VaultEndpoint
        {
            Origin = UpstreamOrigin.Parse(origin),
            Format = format,
            Auth = AuthHeader.FromName(header),
        },
        Key = new StoredKey(SentinelKey.Create().Bytes, "sk-sample-…0000"),
    };
}
