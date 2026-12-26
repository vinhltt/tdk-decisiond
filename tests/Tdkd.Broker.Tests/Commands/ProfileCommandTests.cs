using Tdkd.Contracts;
using Tdkd.TestSupport.Pty;
using Tdkd.Vault.Payload;

namespace Tdkd.Broker.Tests.Commands;

public sealed class ProfileCommandTests : IDisposable
{
    private readonly CommandWorld _world = new();

    public void Dispose() => _world.Dispose();

    [Fact]
    public async Task The_first_profile_becomes_the_default_and_the_next_one_does_not()
    {
        _world.WithVault();

        var first = await _world.RunAsync(_world.UserWithPassphrase, "profile", "add", "sample-dev");
        var second = await _world.RunAsync(_world.UserWithPassphrase, "profile", "add", "sample-work");
        var list = await _world.RunAsync(_world.UserWithPassphrase, "profile", "list");

        Assert.Equal((ExitCodes.Success, ExitCodes.Success), (first.ExitCode, second.ExitCode));
        Assert.Contains("sample-dev is now the default profile, because it is the first one", first.Output);
        Assert.Contains("tdkd-broker key add --profile sample-dev", first.Output);
        Assert.DoesNotContain("default", second.Output);
        Assert.Contains("\"default_profile\": \"sample-dev\"", _world.ReadConfig());
        Assert.Equal(
            """
            PROFILE      DEFAULT  PROVIDERS
            sample-dev   yes      none
            sample-work  no       none
            """.ReplaceLineEndings(),
            list.Output.Trim());
    }

    [Fact]
    public async Task A_default_that_is_set_already_is_left_alone()
    {
        _world.WithVault().WriteConfig("""{"schema_version":1,"default_profile":"sample-old"}""");

        var result = await _world.RunAsync(_world.UserWithPassphrase, "profile", "add", "sample-dev");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Contains("tdkd-broker profile set-default sample-dev", result.Output);
        Assert.Contains("sample-old", _world.ReadConfig());
    }

    [Theory]
    [InlineData("")]
    [InlineData("-sample")]
    [InlineData("sample dev")]
    [InlineData("sämple")]
    [InlineData("sample/dev")]
    public async Task A_name_that_could_not_be_sent_is_refused_before_the_passphrase(string name)
    {
        _world.WithVault();

        foreach (var args in new string[][]
        {
            ["profile", "add", "--", name], ["profile", "bind", "--", _world.PathOf(), name], ["profile", "set-default", "--", name],
            ["profile", "set-models", "--", name, "openrouter"],
        })
        {
            var result = await _world.RunAsync(new UserAtTerminal(), args);

            Assert.Equal(ExitCodes.InvalidUsage, result.ExitCode);
            Assert.Contains("1 to 64 letters, digits, dots, dashes or underscores", result.Error);
        }
    }

    [Fact]
    public async Task A_name_is_used_only_once()
    {
        _world.WithProfile();

        var result = await _world.RunAsync(_world.UserWithPassphrase, "profile", "add", CommandWorld.Profile);

        Assert.Equal(ExitCodes.InvalidUsage, result.ExitCode);
        Assert.Contains("already a profile sample-dev", result.Error);
    }

    [Fact]
    public async Task Removing_a_profile_asks_first_and_clears_the_default_that_pointed_to_it()
    {
        _world.WithProfile(CommandWorld.Provider("openrouter", _world.NewSecret()));
        _world.WriteConfig(
            """{"schema_version":1,"default_profile":"sample-dev","projects":[{"path":"/sample/\u001b[31m","profile":"sample-dev"}]}""");

        var declined = await _world.RunAsync(_world.UserWithPassphrase.Answers("Remove profile sample-dev?", ""), "profile", "rm", "sample-dev");
        var kept = _world.Read(payload => payload.Profiles.Count);
        var removed = await _world.RunAsync(_world.UserWithPassphrase.Answers("Remove profile sample-dev?", "y"), "profile", "rm", "sample-dev");

        Assert.Equal((ExitCodes.InvalidUsage, 1), (declined.ExitCode, kept));
        Assert.Equal(ExitCodes.Success, removed.ExitCode);
        Assert.Contains("holds: openrouter", removed.User.Screen);
        Assert.Contains("until you revoke it at its provider", removed.User.Prose);
        Assert.Contains("was the default profile, and there is none now", removed.Output);
        Assert.Contains("/sample/\\u{1b}[31m still uses sample-dev", removed.Output);
        Assert.DoesNotContain("default_profile", _world.ReadConfig());
        Assert.Empty(_world.Read(payload => payload.Profiles));
    }

    [Fact]
    public async Task Removing_another_profile_keeps_the_default()
    {
        _world.WithVault(payload =>
        {
            payload.Profiles.Add(new VaultProfile { Name = "sample-dev" });
            payload.Profiles.Add(new VaultProfile { Name = "sample-work" });
        });
        _world.WriteConfig("""{"schema_version":1,"default_profile":"sample-dev"}""");

        var result = await _world.RunAsync(_world.UserWithPassphrase.Answers("Remove", "y"), "profile", "rm", "sample-work");

        Assert.DoesNotContain("default", result.Output);
        Assert.Contains("sample-dev", _world.ReadConfig());
    }

    [Fact]
    public async Task An_unknown_profile_is_reported_with_the_known_ones_and_is_not_repeated()
    {
        _world.WithProfile();
        var pasted = _world.NewSecret().Value; // a key in the place of a name must not come back on the screen

        foreach (var args in new string[][]
        {
            ["profile", "rm", pasted], ["profile", "set-provider", pasted, "openrouter"], ["key", "list", "--profile", pasted],
            ["key", "add", "--profile", pasted, "--provider", "openrouter"],
        })
        {
            var result = await _world.RunAsync(_world.UserWithPassphrase, args);

            Assert.Equal(ExitCodes.InvalidUsage, result.ExitCode);
            Assert.Contains("It has: sample-dev.", result.Error);
            Assert.Contains("tdkd-broker profile add <name>", result.Error);
        }
    }

    [Fact]
    public async Task The_default_provider_must_be_in_the_profile()
    {
        _world.WithProfile(
            CommandWorld.Provider("openrouter", _world.NewSecret()), CommandWorld.Endpoint("sample-gw", _world.NewSecret()));

        var unknown = await _world.RunAsync(_world.UserWithPassphrase, "profile", "set-provider", "sample-dev", "openai");
        var changed = await _world.RunAsync(_world.UserWithPassphrase, "profile", "set-provider", "sample-dev", "sample-gw");
        var set = _world.Read(payload => payload.Profiles[0].DefaultBinding);
        var back = await _world.RunAsync(_world.UserWithPassphrase, "profile", "set-provider", "sample-dev", "OpenRouter");

        Assert.Equal(ExitCodes.InvalidUsage, unknown.ExitCode);
        Assert.Contains("It has: openrouter, sample-gw.", unknown.Error);
        Assert.Equal((ExitCodes.Success, "sample-gw"), (changed.ExitCode, set));
        Assert.Equal((ExitCodes.Success, "openrouter"), (back.ExitCode, _world.Read(payload => payload.Profiles[0].DefaultBinding)));
    }

    [Fact]
    public async Task The_commands_for_the_configuration_need_no_vault_and_say_what_they_did_not_check()
    {
        var directory = Directory.CreateDirectory(_world.PathOf("work")).FullName;

        var bound = await _world.RunAsync(
            new UserAtTerminal(), "profile", "bind", directory + "/sample/../", "sample-dev");
        var chosen = await _world.RunAsync(new UserAtTerminal(), "profile", "set-default", "sample-work");
        var missing = await _world.RunAsync(new UserAtTerminal(), "profile", "bind", _world.PathOf("missing"), "sample-dev");

        Assert.Equal(ExitCodes.Success, bound.ExitCode);
        Assert.Contains($"{directory} now uses profile sample-dev.", bound.Output);
        Assert.Contains("cannot tell whether that profile exists", bound.Output);
        Assert.Equal(ExitCodes.Success, chosen.ExitCode);
        Assert.Contains("sample-work is now the default profile.", chosen.Output);
        Assert.Contains("cannot tell whether that profile exists", chosen.Output);
        Assert.Equal(ExitCodes.InvalidUsage, missing.ExitCode);
        Assert.Contains("There is no directory", missing.Error);
        Assert.False(File.Exists(_world.VaultFile));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Every_profile_command_works_in_a_terminal(bool redirect)
    {
        Assert.SkipUnless(PtyHarness.IsSupported, "No terminal harness on this system");
        _world.WithProfile(CommandWorld.Provider("openrouter", _world.NewSecret()));

        (string[] Args, PtyStep[] Steps, string Expected)[] commands =
        [
            (["profile", "add", "sample-work"], [_world.TypePassphrase()], "Added profile sample-work."),
            (["profile", "set-provider", "sample-dev", "openrouter"], [_world.TypePassphrase()], "is now the default provider"),
            (["profile", "set-default", "sample-work"], [], "sample-work is now the default profile."),
            (["profile", "bind", _world.PathOf(), "sample-dev"], [], "now uses profile sample-dev."),
            (["profile", "set-models", "sample-dev", "openrouter/sample-1"], [], "1. openrouter/sample-1"),
            (["profile", "list"], [_world.TypePassphrase()], "sample-work  yes      none"),
            (["profile", "rm", "sample-work"], [_world.TypePassphrase(), PtyStep.TypeText("[y/N] ", "y\n")], "Removed profile sample-work."),
        ];
        foreach (var (args, steps, expected) in commands)
        {
            var (exitCode, output) = await _world.RunInTerminalAsync(redirect, steps, args);

            Assert.True(exitCode == ExitCodes.Success, $"{string.Join(' ', args)} ended with {exitCode}:\n{output}");
            Assert.Contains(expected, output);
        }
    }
}
