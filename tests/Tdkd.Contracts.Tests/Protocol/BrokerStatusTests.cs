using System.Text.Json;
using Tdkd.Contracts.Protocol;
using Tdkd.Contracts.Upstream;

namespace Tdkd.Contracts.Tests.Protocol;

public class BrokerStatusTests
{
    private const string Json =
        """
        {"version":"1.0.0","protection":"L1","expires_at":"2026-01-02T15:04:05+00:00","profiles":[{"name":"sample-dev","default_binding":"openrouter","bindings":[{"name":"openrouter","kind":"provider","origin":"https://openrouter.ai","format":"systemone","key_source":"local-vault","allowed_models":["sample/model-1"],"budget":{"day":"2026-01-02","requests_used":3,"requests_limit":100,"input_tokens_used":1200}},{"name":"sample-endpoint","kind":"endpoint","origin":"https://gateway.sample.example","format":"openai-decisions","budget":{"day":"2026-01-02","requests_used":0,"input_tokens_used":0,"input_tokens_limit":5000}}]}]}
        """;

    private static readonly BrokerStatus Status = new()
    {
        Version = "1.0.0",
        Protection = ProtectionLevel.L1,
        ExpiresAt = new DateTimeOffset(2026, 1, 2, 15, 4, 5, TimeSpan.Zero),
        Profiles =
        [
            new UnlockedProfile
            {
                Name = "sample-dev",
                DefaultBinding = "openrouter",
                Bindings =
                [
                    new BindingStatus
                    {
                        Name = "openrouter",
                        Kind = BindingKind.Provider,
                        Origin = "https://openrouter.ai",
                        Format = WireFormat.SystemOne,
                        KeySource = KeySourceKind.LocalVault,
                        AllowedModels = ["sample/model-1"],
                        Budget = new BudgetStatus
                        {
                            Day = new DateOnly(2026, 1, 2), RequestsUsed = 3, RequestsLimit = 100, InputTokensUsed = 1200,
                        },
                    },
                    new BindingStatus
                    {
                        Name = "sample-endpoint",
                        Kind = BindingKind.Endpoint,
                        Origin = "https://gateway.sample.example",
                        Format = WireFormat.OpenAiDecisions,
                        Budget = new BudgetStatus
                        {
                            Day = new DateOnly(2026, 1, 2), RequestsUsed = 0, InputTokensUsed = 0, InputTokensLimit = 5000,
                        },
                    },
                ],
            },
        ],
    };

    [Fact]
    public void Serializes_to_the_documented_shape()
    {
        Assert.Equal(Json, JsonSerializer.Serialize(Status, ContractsJsonContext.Default.BrokerStatus));
    }

    [Fact]
    public void Survives_a_round_trip()
    {
        var read = JsonSerializer.Deserialize(Json, ContractsJsonContext.Default.BrokerStatus);

        Assert.Equivalent(Status, read, strict: true);
    }

    [Fact]
    public void Missing_allowlist_and_empty_allowlist_stay_different()
    {
        var bindings = Status.Profiles[0].Bindings;
        var json = JsonSerializer.Serialize(
            Status with { Profiles = [Status.Profiles[0] with { Bindings = [bindings[1], bindings[1] with { AllowedModels = [] }] }] },
            ContractsJsonContext.Default.BrokerStatus);

        var read = JsonSerializer.Deserialize(json, ContractsJsonContext.Default.BrokerStatus)!.Profiles[0].Bindings;

        Assert.Null(read[0].AllowedModels);
        Assert.Empty(read[1].AllowedModels!);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"version":"1.0.0","protection":"L9","profiles":[]}""")]
    [InlineData("""{"version":"1.0.0","protection":"L1","profiles":null}""")]
    public void A_listener_that_is_not_a_broker_is_rejected(string json)
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(json, ContractsJsonContext.Default.BrokerStatus));
    }

    [Theory]
    [InlineData(KeySourceKind.LocalVault, "\"local-vault\"")]
    [InlineData(KeySourceKind.Env, "\"env\"")]
    [InlineData(KeySourceKind.Exec, "\"exec\"")]
    public void Key_sources_have_fixed_names(KeySourceKind kind, string json)
    {
        Assert.Equal(json, JsonSerializer.Serialize(kind, ContractsJsonContext.Default.KeySourceKind));
    }
}
