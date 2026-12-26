using Tdkd.Broker.Commands;
using Tdkd.Contracts;
using Tdkd.Contracts.Configuration;

namespace Tdkd.Broker.Tests.Commands;

/// <summary><c>profile set-models</c>, and what other commands do with the list it makes.</summary>
public sealed class ModelOrderCommandTests : IDisposable
{
    private const string OwnList =
        """{"schema_version":1,"model_order":[{"profile":"sample-dev","models":[{"provider":"openrouter","model":"sample-1"},{"provider":"sample-gw"}]}]}""";

    private readonly CommandWorld _world = new();

    public void Dispose() => _world.Dispose();

    [Fact]
    public async Task A_list_is_stored_in_its_order_and_explained()
    {
        var result = await SetAsync("OpenRouter/sample/model-1", "typesafe", "sample-gw/@sample/model:2", "openrouter");

        Assert.Equal((ExitCodes.Success, ""), (result.ExitCode, result.Error));
        var order = Assert.Single(ReadOrders());
        Assert.Equal("sample-dev", order.Profile);
        Assert.Equal(
            [new("openrouter", "sample/model-1"), new("typesafe"), new("sample-gw", "@sample/model:2"), new ModelChoice("openrouter")],
            order.Models);
        Assert.Contains(
            """
              1. openrouter/sample/model-1
              2. typesafe (its default model)
              3. sample-gw/@sample/model:2
              4. openrouter (its default model)
            """.ReplaceLineEndings(),
            result.Output);
        Assert.Contains("The content of a question can go to every provider in this list.", result.Output);
        Assert.Contains("a limit has to be set for each of them with 'tdkd-broker budget set'", result.Output);
        Assert.Contains("cannot tell whether that profile exists, has these providers and allows these models", result.Output);
        Assert.Contains("tdkd models --profile sample-dev", result.Output);
        Assert.DoesNotContain("no fallback", result.Output);
        Assert.False(File.Exists(_world.VaultFile));
    }

    [Fact]
    public async Task A_list_with_one_entry_only_chooses_the_model()
    {
        var result = await SetAsync("openrouter/sample-1");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Contains("  1. openrouter/sample-1", result.Output);
        Assert.Contains("This only chooses the model. There is no fallback", result.Output);
        Assert.DoesNotContain("every provider", result.Output);
        Assert.Contains("tdkd models --profile sample-dev", result.Output);
    }

    [Fact]
    public async Task A_new_list_replaces_the_old_one_and_none_removes_it()
    {
        await SetAsync("openrouter/sample-1", "typesafe");
        await SetAsync("openai");
        var replaced = Assert.Single(ReadOrders());

        var removed = await SetAsync("--none");
        var again = await SetAsync("--none");

        Assert.Equal([new ModelChoice("openai")], replaced.Models);
        Assert.Equal((ExitCodes.Success, ExitCodes.Success), (removed.ExitCode, again.ExitCode));
        Assert.Contains("Removed the list of models of sample-dev", removed.Output);
        Assert.Contains("cannot tell whether that profile exists", removed.Output);
        Assert.Contains("has no list of models, so nothing was changed", again.Output);
        Assert.DoesNotContain("model_order", _world.ReadConfig());
    }

    [Theory]
    [InlineData("not both")]
    [InlineData("not both", "openrouter", "--none")]
    [InlineData("at most 4 entries", "openrouter/a", "openrouter/b", "openrouter/c", "openrouter/d", "openrouter/e")]
    [InlineData("Entry 1 does not begin with a valid name", "")]
    [InlineData("Entry 1 does not begin with a valid name", "/sample-1")]
    [InlineData("Entry 2 does not begin with a valid name", "openrouter", "sample gw/sample-1")]
    [InlineData("Entry 1 has no valid model id", "openrouter/")]
    [InlineData("Entry 1 has no valid model id", "openrouter/sample 1")]
    [InlineData("Entry 2 has no valid model id", "openrouter", "openrouter/sämple")]
    [InlineData("Entry 3 is the same provider and model as entry 1", "openrouter/sample-1", "typesafe", "OpenRouter/sample-1")]
    [InlineData("Entry 2 is the same provider and model as entry 1", "typesafe", "typesafe")]
    public async Task A_list_that_cannot_work_is_refused_and_changes_nothing(string reason, params string[] entries)
    {
        _world.WriteConfig(OwnList);

        var result = await SetAsync(entries);

        Assert.Equal((ExitCodes.InvalidUsage, ""), (result.ExitCode, result.Output));
        Assert.Contains(reason, result.Error);
        Assert.Equal(OwnList, _world.ReadConfig());
    }

    [Fact]
    public async Task A_model_id_that_is_too_long_is_refused()
    {
        var longest = new string('m', ModelId.MaxLength);

        var accepted = await SetAsync($"openrouter/{longest}");
        var refused = await SetAsync($"openrouter/{longest}m");

        Assert.Equal((ExitCodes.Success, ExitCodes.InvalidUsage), (accepted.ExitCode, refused.ExitCode));
        Assert.Contains("1 to 200 visible characters", refused.Error);
    }

    /// <summary>The world checks every output for the secrets that it made.</summary>
    [Fact]
    public async Task A_key_in_the_wrong_place_is_not_repeated()
    {
        var pasted = _world.NewSecret().Value;

        foreach (var args in new string[][]
        {
            [pasted + "?", "openrouter"],
            ["sample-dev", "--none", pasted],
            ["sample-dev", pasted + "?"],
            ["sample-dev", $"openrouter/{pasted} "],
            ["sample-dev", pasted, pasted],
            ["sample-dev", $"--{pasted}"],
            ["sample-dev", $"--none={pasted}"],
            ["sample-dev", "a", "b", "c", "d", pasted],
        })
        {
            var result = await _world.RunAsync(new UserAtTerminal(), ["profile", "set-models", .. args]);

            Assert.Equal((ExitCodes.InvalidUsage, ""), (result.ExitCode, result.Output));
        }

        Assert.False(File.Exists(_world.Paths.ConfigFile));
    }

    [Fact]
    public async Task Removing_a_profile_removes_its_list_and_no_other_one()
    {
        _world.WithProfile(CommandWorld.Provider("openrouter", _world.NewSecret()));
        await SetAsync("openrouter/sample-1", "typesafe");
        await _world.RunAsync(new UserAtTerminal(), "profile", "set-models", "sample-work", "openai");

        var removed = await _world.RunAsync(_world.UserWithPassphrase.Answers("Remove profile", "y"), "profile", "rm", "sample-dev");

        Assert.Equal((ExitCodes.Success, ""), (removed.ExitCode, removed.Error));
        Assert.Contains("Removed the list of models of sample-dev as well.", removed.Output);
        Assert.Equal("sample-work", Assert.Single(ReadOrders()).Profile);
    }

    [Fact]
    public async Task A_list_that_was_set_while_the_command_waited_for_an_answer_is_kept()
    {
        _world.WithProfile();
        await SetAsync("openrouter/sample-1");
        var user = _world.UserWithPassphrase.Answers("Remove profile", () =>
        {
            UserConfigFile.Load(_world.Paths.ConfigFile).SetModelOrder("sample-work", [new ModelChoice("openai")]);
            return "y";
        });

        var removed = await _world.RunAsync(user, "profile", "rm", "sample-dev");

        Assert.Equal(ExitCodes.Success, removed.ExitCode);
        Assert.Equal("sample-work", Assert.Single(ReadOrders()).Profile);
    }

    [Fact]
    public async Task Removing_a_profile_without_a_list_does_not_mention_one()
    {
        _world.WithProfile();
        await _world.RunAsync(new UserAtTerminal(), "profile", "set-models", "sample-work", "openai");
        var before = _world.ReadConfig();

        var removed = await _world.RunAsync(_world.UserWithPassphrase.Answers("Remove profile", "y"), "profile", "rm", "sample-dev");

        Assert.Equal(ExitCodes.Success, removed.ExitCode);
        Assert.DoesNotContain("list of models", removed.Output);
        Assert.Equal(before, _world.ReadConfig());
    }

    [Theory]
    [InlineData("key rm openrouter", "openrouter")]
    [InlineData("endpoint rm sample-gw", "sample-gw")]
    public async Task Removing_what_the_list_names_says_how_to_change_the_list(string command, string name)
    {
        WithProviderAndEndpoint();
        _world.WriteConfig(OwnList.Replace("openrouter", "OpenRouter", StringComparison.Ordinal));
        var before = _world.ReadConfig();

        var removed = await RemoveAsync(command);

        Assert.Equal((ExitCodes.Success, ""), (removed.ExitCode, removed.Error));
        Assert.Contains($"The list of models of sample-dev still names {name}", removed.Output);
        Assert.Contains("tdkd-broker profile set-models sample-dev <entry>...", removed.Output);
        Assert.Equal(before, _world.ReadConfig());
    }

    [Theory]
    [InlineData("key rm openrouter", """{"schema_version":1}""")]
    [InlineData("key rm openrouter", """{"schema_version":1,"model_order":[{"profile":"sample-dev","models":[{"provider":"sample-gw","model":"openrouter"}]}]}""")]
    [InlineData("key rm openrouter", """{"schema_version":1,"model_order":[{"profile":"sample-work","models":[{"provider":"openrouter"}]}]}""")]
    [InlineData("endpoint rm sample-gw", """{"schema_version":1,"model_order":[{"profile":"sample-dev","models":[{"provider":"openrouter"}]}]}""")]
    [InlineData("key rm sample-gw", OwnList)] // The endpoint stays in the profile and is called without a key.
    public async Task Removing_what_no_list_of_the_profile_names_is_silent_about_lists(string command, string config)
    {
        WithProviderAndEndpoint();
        _world.WriteConfig(config);

        var removed = await RemoveAsync(command);

        Assert.Equal(ExitCodes.Success, removed.ExitCode);
        Assert.DoesNotContain("list of models", removed.Output);
    }

    [Theory]
    [InlineData("key rm openrouter", "sample")]
    [InlineData("endpoint rm sample-gw", "sample")]
    [InlineData("key rm openrouter", """{"schema_version":1,"model_order":[null]}""")]
    [InlineData("key rm openrouter", """{"schema_version":1,"\ud800":1}""")]
    [InlineData("key rm openrouter", """{"schema_version":1,"default_profile":"\ud800"}""")]
    public async Task A_key_can_be_removed_although_the_settings_cannot_be_read(string command, string config)
    {
        WithProviderAndEndpoint();
        _world.WriteConfig(config);

        var removed = await RemoveAsync(command);

        Assert.Equal((ExitCodes.Success, ""), (removed.ExitCode, removed.Error));
        Assert.Contains($"{_world.Paths.ConfigFile} could not be read, so check there", removed.Output);
        Assert.Single(_world.Read(payload => payload.Profiles[0].Bindings));
        Assert.Equal(config, _world.ReadConfig());
    }

    /// <summary>The service has several users, and an administrator who works on its vault is not one of them.</summary>
    [Fact]
    public async Task Commands_for_the_service_leave_the_lists_of_the_user_alone()
    {
        _world.Service.Installed();
        _world.WriteConfig(OwnList);
        await RunAsync(new UserAtTerminal(), "profile add sample-dev");
        await RunAsync(new UserAtTerminal().Types("Key for openrouter", _world.NewSecret()), "key add --profile sample-dev --provider openrouter");
        await RunAsync(
            new UserAtTerminal().Types("Key for sample-gw", _world.NewSecret()),
            "endpoint add sample-gw --profile sample-dev --origin https://sample.example --format systemone --auth-header x-api-key");

        await RunAsync(new UserAtTerminal().Answers("Remove the key", "y"), "key rm openrouter --profile sample-dev");
        await RunAsync(new UserAtTerminal().Answers("Remove endpoint", "y"), "endpoint rm sample-gw --profile sample-dev");
        var removed = await RunAsync(new UserAtTerminal().Answers("Remove profile", "y"), "profile rm sample-dev", saysNothing: false);

        Assert.Contains("tdkd-broker profile set-models sample-dev --none", removed.Output);
        Assert.Equal(OwnList, _world.ReadConfig());

        async Task<CommandResult> RunAsync(UserAtTerminal user, string command, bool saysNothing = true)
        {
            var result = await _world.RunAsync(user, [.. command.Split(' '), "--service"]);
            Assert.True(result.ExitCode == ExitCodes.Success, result.Everything);
            Assert.Equal(saysNothing, !result.Output.Contains("list of models", StringComparison.Ordinal));
            return result;
        }
    }

    private void WithProviderAndEndpoint() => _world.WithProfile(
        CommandWorld.Provider("openrouter", _world.NewSecret()), CommandWorld.Endpoint("sample-gw", _world.NewSecret()));

    private Task<CommandResult> SetAsync(params string[] entries) =>
        _world.RunAsync(new UserAtTerminal(), ["profile", "set-models", CommandWorld.Profile, .. entries]);

    private Task<CommandResult> RemoveAsync(string command) =>
        _world.RunAsync(_world.UserWithPassphrase.Answers("Remove", "y"), [.. command.Split(' '), "--profile", CommandWorld.Profile]);

    private IReadOnlyList<ModelOrder> ReadOrders() =>
        UserConfigFile.Load(_world.Paths.ConfigFile).ModelOrders;
}
