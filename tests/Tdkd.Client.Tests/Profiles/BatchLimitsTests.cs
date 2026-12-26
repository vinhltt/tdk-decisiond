using System.Text.Json;
using Tdkd.Client.Profiles;
using Tdkd.Contracts;

namespace Tdkd.Client.Tests.Profiles;

public class BatchLimitsTests
{
    private const string Documented =
        """
        {
          "schema_version": 1,
          "rate_limits": { "max_parallel": 3, "requests_per_minute": 0 },
          "providers": {
            "openrouter":   { "rate_limits": { "requests_per_minute": 20 } },
            "sample-local": { "rate_limits": { "max_parallel": 8 } }
          },
          "profiles": {
            "sample-dev": { "providers": { "openrouter": { "rate_limits": { "max_parallel": 4 } } } }
          }
        }
        """;

    [Theory]
    [InlineData("openrouter", "sample-dev", "4 at a time (profile), 20 requests per minute (provider)")]
    [InlineData("openrouter", "sample-other", "3 at a time (root), 20 requests per minute (provider)")]
    [InlineData("openrouter", null, "3 at a time (root), 20 requests per minute (provider)")]
    [InlineData("sample-local", "sample-dev", "8 at a time (provider), no limit per minute (root)")]
    [InlineData("typesafe", "sample-dev", "3 at a time (root), no limit per minute (root)")]
    public void Each_number_comes_from_the_most_exact_level_that_has_it(string provider, string? profile, string limits) =>
        Assert.Equal(limits, Read(Documented, provider, profile));

    /// <summary>A list of models skips an entry in another spelling, so limits in one do not count either.</summary>
    [Fact]
    public void A_name_counts_only_as_the_vault_spells_it() => Assert.Equal(
        "2 at a time (default), no limit per minute (default)",
        Read("""{"providers":{"OpenRouter":{"rate_limits":{"max_parallel":4}}}}""", "openrouter", null));

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"rate_limits":{},"providers":{"openrouter":{}},"profiles":{"sample-dev":{}}}""")]
    [InlineData("""{"profiles":{"sample-dev":{"providers":{"openrouter":{"rate_limits":{}}}}}}""")]
    public void Without_a_number_the_defaults_count(string json) =>
        Assert.Equal("2 at a time (default), no limit per minute (default)", Read(json, "openrouter", "sample-dev"));

    /// <summary>A zero is a number: it lifts the limit of the level below it.</summary>
    [Fact]
    public void A_profile_can_lift_the_limit_of_a_provider() => Assert.Equal(
        "2 at a time (default), no limit per minute (profile)",
        Read(
            """{"providers":{"openrouter":{"rate_limits":{"requests_per_minute":20}}},"profiles":{"sample-dev":{"providers":{"openrouter":{"rate_limits":{"requests_per_minute":0}}}}}}""",
            "openrouter",
            "sample-dev"));

    private static string Read(string json, string provider, string? profile) =>
        BatchLimits.In(JsonSerializer.Deserialize(json, ContractsJsonContext.Default.UserConfig)!, provider, profile).ToString();
}
