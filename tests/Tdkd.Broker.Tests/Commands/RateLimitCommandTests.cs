using System.Text.Json;
using System.Text.Json.Nodes;
using Tdkd.Broker.Commands;
using Tdkd.Contracts;
using Tdkd.Contracts.Configuration;

namespace Tdkd.Broker.Tests.Commands;

/// <summary><c>rate-limit set</c> and <c>rm</c>, and what other commands do with the limits they store.</summary>
public sealed class RateLimitCommandTests : IDisposable
{
    private const string OwnLimits =
        """{"schema_version":1,"rate_limits":{"max_parallel":3},"providers":{"openrouter":{"rate_limits":{"requests_per_minute":20}}},"profiles":{"sample-dev":{"providers":{"openrouter":{"rate_limits":{"max_parallel":4}}}}}}""";

    private readonly CommandWorld _world = new();

    public void Dispose() => _world.Dispose();

    [Fact]
    public async Task Each_level_is_stored_where_the_client_reads_it()
    {
        var root = await RunAsync("set --max-parallel 3");
        var provider = await RunAsync("set --provider OpenRouter --requests-per-minute 20");
        var profile = await RunAsync("set --profile sample-dev --provider openrouter --max-parallel 4 --requests-per-minute 0");

        AssertConfig(
            """{"schema_version":1,"rate_limits":{"max_parallel":3},"providers":{"openrouter":{"rate_limits":{"requests_per_minute":20}}},"profiles":{"sample-dev":{"providers":{"openrouter":{"rate_limits":{"max_parallel":4,"requests_per_minute":0}}}}}}""");
        Assert.Contains(
            "The batch limits for every provider are now: questions at a time: 3, requests per minute: not set at this level.",
            root.Output);
        Assert.Contains(
            "The batch limits for openrouter in every profile are now: questions at a time: not set at this level, requests per minute: 20.",
            provider.Output);
        Assert.Contains(
            "The batch limits for openrouter in profile sample-dev are now: questions at a time: 4, requests per minute: no limit.",
            profile.Output);
        Assert.All([root, provider, profile], result =>
        {
            Assert.Equal((ExitCodes.Success, ""), (result.ExitCode, result.Error));
            Assert.Contains("cannot tell whether such a profile, provider or endpoint exists", result.Output);
            Assert.Contains("tdkd status", result.Output);
        });
        Assert.False(File.Exists(_world.VaultFile));
    }

    [Fact]
    public async Task The_number_that_is_not_named_stays()
    {
        await RunAsync("set --provider openrouter --max-parallel 4 --requests-per-minute 20");

        var changed = await RunAsync("set --provider openrouter --requests-per-minute 30");

        Assert.Contains("questions at a time: 4, requests per minute: 30", changed.Output);
        AssertConfig("""{"schema_version":1,"providers":{"openrouter":{"rate_limits":{"max_parallel":4,"requests_per_minute":30}}}}""");
    }

    [Theory]
    [InlineData("rm", """{"schema_version":1,"providers":{"openrouter":{"rate_limits":{"requests_per_minute":20}}},"profiles":{"sample-dev":{"providers":{"openrouter":{"rate_limits":{"max_parallel":4}}}}}}""")]
    [InlineData("rm --provider openrouter", """{"schema_version":1,"rate_limits":{"max_parallel":3},"profiles":{"sample-dev":{"providers":{"openrouter":{"rate_limits":{"max_parallel":4}}}}}}""")]
    [InlineData("rm --profile sample-dev --provider openrouter", """{"schema_version":1,"rate_limits":{"max_parallel":3},"providers":{"openrouter":{"rate_limits":{"requests_per_minute":20}}}}""")]
    public async Task One_level_is_removed_without_an_empty_object_left_behind(string command, string expected)
    {
        _world.WriteConfig(OwnLimits);

        var removed = await RunAsync(command);

        Assert.Equal((ExitCodes.Success, ""), (removed.ExitCode, removed.Error));
        Assert.Contains("Removed the batch limits for", removed.Output);
        AssertConfig(expected);
    }

    [Theory]
    [InlineData("rm --provider typesafe")]
    [InlineData("rm --profile sample-work --provider openrouter")]
    [InlineData("rm --profile sample-dev --provider typesafe")]
    public async Task Nothing_changes_when_the_level_has_no_limits(string command)
    {
        _world.WriteConfig(OwnLimits);

        var removed = await RunAsync(command);

        Assert.Equal(ExitCodes.Success, removed.ExitCode);
        Assert.Contains("so nothing was changed", removed.Output);
        Assert.Equal(OwnLimits, _world.ReadConfig());
    }

    [Fact]
    public async Task Fields_that_this_version_does_not_know_stay()
    {
        _world.WriteConfig(
            """{"schema_version":1,"sample_field":[1],"providers":{"openrouter":{"sample_field":2,"rate_limits":{"max_parallel":1,"sample_field":3}}}}""");

        await RunAsync("set --provider openrouter --max-parallel 2");
        AssertConfig(
            """{"schema_version":1,"sample_field":[1],"providers":{"openrouter":{"sample_field":2,"rate_limits":{"max_parallel":2,"sample_field":3}}}}""");

        await RunAsync("rm --provider openrouter");
        AssertConfig("""{"schema_version":1,"sample_field":[1],"providers":{"openrouter":{"sample_field":2}}}""");
    }

    [Theory]
    [InlineData("set", "Name a limit with --max-parallel or --requests-per-minute")]
    [InlineData("set --provider openrouter", "Name a limit with --max-parallel or --requests-per-minute")]
    [InlineData("set --profile sample-dev --max-parallel 2", "because each provider has its own rate limit. Add --provider")]
    [InlineData("rm --profile sample-dev", "because each provider has its own rate limit. Add --provider")]
    [InlineData("set --profile sample/dev --provider openrouter --max-parallel 2", "not a valid profile name")]
    [InlineData("set --provider open/router --max-parallel 2", "not a valid name of a provider or endpoint")]
    public async Task A_level_or_a_limit_that_is_missing_or_wrong_is_explained(string command, string reason)
    {
        _world.WriteConfig(OwnLimits);

        var result = await RunAsync(command);

        Assert.Equal((ExitCodes.InvalidUsage, ""), (result.ExitCode, result.Output));
        Assert.Contains(reason, result.Error);
        Assert.Equal(OwnLimits, _world.ReadConfig());
    }

    /// <summary>The world checks every output for the secrets that it made.</summary>
    [Fact]
    public async Task A_key_in_the_wrong_place_is_not_repeated()
    {
        var pasted = _world.NewSecret().Value;

        foreach (var args in new string[][]
        {
            ["set", "--provider", pasted + "?", "--max-parallel", "2"],
            ["set", "--profile", pasted + "?", "--provider", "openrouter", "--max-parallel", "2"],
            ["set", "--profile", pasted, "--max-parallel", "2"],
            ["rm", "--provider", pasted + "?"],
        })
        {
            Assert.Equal(ExitCodes.InvalidUsage, (await _world.RunAsync(new UserAtTerminal(), ["rate-limit", .. args])).ExitCode);
        }

        Assert.False(File.Exists(_world.Paths.ConfigFile));
    }

    [Theory]
    [InlineData("""{"schema_version":1,"rate_limits":null}""")]
    [InlineData("""{"schema_version":1,"providers":{"openrouter":null}}""")]
    [InlineData("""{"schema_version":1,"providers":{"openrouter":{},"openrouter":{}}}""")]
    [InlineData("""{"schema_version":1,"profiles":{"sample-dev":null}}""")]
    [InlineData("""{"schema_version":1,"profiles":{"sample-dev":{"providers":{"openrouter":null}}}}""")]
    [InlineData("""{"schema_version":1,"rate_limits":{"max_parallel":"2"}}""")]
    public async Task A_damaged_file_is_left_as_it_is(string content)
    {
        _world.WriteConfig(content);

        var set = await RunAsync("set --max-parallel 2");
        var removed = await RunAsync("rm");

        Assert.Equal((ExitCodes.InternalError, ExitCodes.InternalError), (set.ExitCode, removed.ExitCode));
        Assert.Contains("left as it is", set.Error);
        Assert.Equal(content, _world.ReadConfig());
    }

    [Fact]
    public async Task A_number_that_is_out_of_range_can_be_corrected()
    {
        _world.WriteConfig("""{"schema_version":1,"rate_limits":{"max_parallel":1000}}""");

        Assert.Equal(ExitCodes.Success, (await RunAsync("set --max-parallel 2")).ExitCode);

        AssertConfig("""{"schema_version":1,"rate_limits":{"max_parallel":2}}""");
    }

    [Fact]
    public async Task Removing_a_profile_removes_its_limits_and_no_other_ones()
    {
        _world.WithProfile();
        _world.WriteConfig(OwnLimits);

        var removed = await _world.RunAsync(_world.UserWithPassphrase.Answers("Remove profile", "y"), "profile", "rm", "sample-dev");

        Assert.Equal((ExitCodes.Success, ""), (removed.ExitCode, removed.Error));
        Assert.Contains("Removed the batch limits of sample-dev as well.", removed.Output);
        AssertConfig(
            """{"schema_version":1,"rate_limits":{"max_parallel":3},"providers":{"openrouter":{"rate_limits":{"requests_per_minute":20}}}}""");
    }

    [Theory]
    [InlineData("key rm openrouter", "openrouter", true)]
    [InlineData("endpoint rm sample-gw", "sample-gw", true)]
    [InlineData("key rm openrouter", "sample-gw", false)]
    [InlineData("key rm sample-gw", "sample-gw", false)] // The endpoint stays in the profile and is called without a key.
    public async Task Removing_a_provider_keeps_its_limits_and_says_so(string command, string limited, bool isMentioned)
    {
        _world.WithProfile(
            CommandWorld.Provider("openrouter", _world.NewSecret()), CommandWorld.Endpoint("sample-gw", _world.NewSecret()));
        await RunAsync($"set --profile sample-dev --provider {limited} --max-parallel 4");
        var before = _world.ReadConfig();

        var removed = await _world.RunAsync(
            _world.UserWithPassphrase.Answers("Remove", "y"), [.. command.Split(' '), "--profile", CommandWorld.Profile]);

        Assert.Equal((ExitCodes.Success, ""), (removed.ExitCode, removed.Error));
        Assert.Equal(isMentioned, removed.Output.Contains($"still have batch limits for {limited}", StringComparison.Ordinal));
        Assert.Equal(
            isMentioned,
            removed.Output.Contains($"tdkd-broker rate-limit rm --profile sample-dev --provider {limited}", StringComparison.Ordinal));
        Assert.Equal(before, _world.ReadConfig());
    }

    /// <summary>The client does not read another spelling as the provider, but the user can still get rid of it.</summary>
    [Fact]
    public async Task Limits_in_another_spelling_are_removed_by_the_command_that_the_notice_names()
    {
        _world.WithProfile(CommandWorld.Provider("openrouter", _world.NewSecret()));
        _world.WriteConfig(OwnLimits.Replace("openrouter", "OpenRouter", StringComparison.Ordinal));

        var removed = await _world.RunAsync(
            _world.UserWithPassphrase.Answers("Remove", "y"), "key", "rm", "openrouter", "--profile", CommandWorld.Profile);
        Assert.Contains("tdkd ignores them, because they are written for OpenRouter.", removed.Output);
        var command = removed.Output.ReplaceLineEndings("\n").Split('\n').Single(line => line.Contains("rate-limit rm", StringComparison.Ordinal));

        var result = await _world.RunAsync(new UserAtTerminal(), command.Trim().Split(' ')[1..]);

        Assert.Contains("Removed the batch limits for openrouter in profile sample-dev.", result.Output);
        AssertConfig(
            """{"schema_version":1,"rate_limits":{"max_parallel":3},"providers":{"OpenRouter":{"rate_limits":{"requests_per_minute":20}}}}""");
        await RunAsync("rm --provider openrouter");
        AssertConfig("""{"schema_version":1,"rate_limits":{"max_parallel":3}}""");
    }

    [Fact]
    public async Task Every_spelling_of_a_provider_is_removed()
    {
        _world.WriteConfig(
            """{"schema_version":1,"providers":{"OpenRouter":{"rate_limits":{"max_parallel":2}},"openrouter":{"rate_limits":{"max_parallel":3}}}}""");

        await RunAsync("rm --provider OPENROUTER");

        AssertConfig("""{"schema_version":1}""");
    }

    private Task<CommandResult> RunAsync(string command) =>
        _world.RunAsync(new UserAtTerminal(), ["rate-limit", .. command.Split(' ')]);

    private void AssertConfig(string expected)
    {
        Assert.Equal(expected, JsonNode.Parse(_world.ReadConfig())!.ToJsonString());

        // The client reads the file with the same types.
        Assert.NotNull(JsonSerializer.Deserialize(_world.ReadConfig(), ContractsJsonContext.Default.UserConfig));
    }
}
