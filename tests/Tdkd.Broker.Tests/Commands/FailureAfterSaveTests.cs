using Tdkd.Contracts;
using Tdkd.TestSupport;

namespace Tdkd.Broker.Tests.Commands;

/// <summary>
/// The disk fails in the middle of a command that writes to the vault. What the command says has to follow from what is on the
/// disk then: advice to repeat a change that is in force leads users to throw a new passphrase away.
/// </summary>
public sealed class FailureAfterSaveTests : IDisposable
{
    private const string Repeat = "run the command again";

    private readonly CommandWorld _world = new();

    public void Dispose() => _world.Dispose();

    [Theory]
    [InlineData("profile add sample-new", "Added profile sample-new.")]
    [InlineData("profile set-provider sample-dev openrouter", "openrouter")]
    [InlineData("model allow sample-1 --profile sample-dev --provider openrouter", "now allows only: sample-1")]
    [InlineData("budget set --profile sample-dev --provider openrouter --requests-per-day 10", "10")]
    public async Task A_change_that_is_saved_is_reported_as_saved(string command, string result)
    {
        _world.WithProfile(CommandWorld.Provider("openrouter", _world.NewSecret()));
        var before = _world.Generation;
        BreakWritesOf(_world.Paths.StateDirectory, "vault-generation");

        var saved = await _world.RunAsync(_world.UserWithPassphrase, command.Split(' '));

        Assert.Equal(before + 1, _world.Generation);
        Assert.Equal(ExitCodes.InternalError, saved.ExitCode);
        Assert.Contains(result, saved.Output);
        Assert.Contains("The change is saved", saved.Error);
        Assert.Contains("vault-generation", saved.Error);
        Assert.DoesNotContain(Repeat, saved.Error);
    }

    [Fact]
    public async Task The_rest_of_a_command_is_done_although_the_disk_failed_after_the_save()
    {
        _world.WithVault();
        BreakWritesOf(_world.Paths.StateDirectory, "vault-generation");

        var added = await _world.RunAsync(_world.UserWithPassphrase, "profile", "add", "sample-new");

        Assert.Equal(ExitCodes.InternalError, added.ExitCode);
        Assert.Contains("sample-new is now the default profile", added.Output);
        Assert.Contains("\"default_profile\": \"sample-new\"", _world.ReadConfig());
        Assert.Contains("Next:", added.Output);
    }

    /// <summary>The same command would only say that there is such a profile already.</summary>
    [Fact]
    public async Task A_new_profile_is_saved_although_the_settings_are_not()
    {
        _world.WithVault();
        var repair = BreakWritesOfSettings();

        var added = await _world.RunAsync(_world.UserWithPassphrase, "profile", "add", "sample-new");

        Assert.Equal(ExitCodes.InternalError, added.ExitCode);
        Assert.Contains("Added profile sample-new.", added.Output);
        Assert.Contains("Next:", added.Output);
        Assert.DoesNotContain("is now the default profile", added.Output);
        Assert.Contains("The vault is saved, so do not run this command again.", added.Error);
        Assert.Contains("'tdkd-broker profile set-default sample-new'", added.Error);

        repair();
        var remedy = await _world.RunAsync(new UserAtTerminal(), "profile", "set-default", "sample-new");
        Assert.Equal(ExitCodes.Success, remedy.ExitCode);
        Assert.Contains("\"default_profile\": \"sample-new\"", _world.ReadConfig());
    }

    [Fact]
    public async Task A_profile_is_removed_although_the_settings_still_name_it()
    {
        _world.WithProfile(CommandWorld.Provider("openrouter", _world.NewSecret()));
        _world.WriteConfig("""{"schema_version":1,"default_profile":"sample-dev"}""");
        BreakWritesOfSettings();

        var removed = await _world.RunAsync(
            _world.UserWithPassphrase.Answers("Remove profile sample-dev?", "y"), "profile", "rm", "sample-dev");

        Assert.Empty(_world.Read(payload => payload.Profiles));
        Assert.Equal(ExitCodes.InternalError, removed.ExitCode);
        Assert.Contains("Removed profile sample-dev", removed.Output);
        Assert.Contains("The vault is saved, so do not run this command again.", removed.Error);
        Assert.Contains("sample-dev is still named as the default profile", removed.Error);
        Assert.Contains("'tdkd-broker profile set-default <name>'", removed.Error);
    }

    [Fact]
    public async Task A_profile_is_removed_although_its_list_of_models_stays()
    {
        _world.WithProfile();
        await _world.RunAsync(new UserAtTerminal(), "profile", "set-models", "sample-dev", "openrouter", "typesafe");
        var repair = BreakWritesOfSettings();

        var removed = await _world.RunAsync(
            _world.UserWithPassphrase.Answers("Remove profile sample-dev?", "y"), "profile", "rm", "sample-dev");

        Assert.Empty(_world.Read(payload => payload.Profiles));
        Assert.Equal(ExitCodes.InternalError, removed.ExitCode);
        Assert.Contains("Removed profile sample-dev", removed.Output);
        Assert.DoesNotContain("list of models", removed.Output);
        Assert.Contains("The vault is saved, so do not run this command again.", removed.Error);
        Assert.Contains("The list of models of sample-dev is still in the settings", removed.Error);
        Assert.Contains("'tdkd-broker profile set-models sample-dev --none'", removed.Error);

        repair();
        var remedy = await _world.RunAsync(new UserAtTerminal(), "profile", "set-models", "sample-dev", "--none");
        Assert.Equal(ExitCodes.Success, remedy.ExitCode);
        Assert.DoesNotContain("model_order", _world.ReadConfig());
    }

    [Fact]
    public async Task Both_failures_after_a_save_are_reported()
    {
        _world.WithVault();
        BreakWritesOf(_world.Paths.StateDirectory, "vault-generation");
        BreakWritesOfSettings();

        var added = await _world.RunAsync(_world.UserWithPassphrase, "profile", "add", "sample-new");

        Assert.Equal(ExitCodes.InternalError, added.ExitCode);
        Assert.Contains("vault-generation", added.Error);
        Assert.Contains("'tdkd-broker profile set-default sample-new'", added.Error);
    }

    [Fact]
    public async Task A_change_that_is_not_saved_can_be_repeated()
    {
        _world.WithVault();
        BreakWritesOf(_world.Paths.DataDirectory, "vault.age");

        var failed = await _world.RunAsync(_world.UserWithPassphrase, "profile", "add", "sample-new");

        Assert.Equal((ExitCodes.InternalError, ""), (failed.ExitCode, failed.Output));
        Assert.Contains(Repeat, failed.Error);
        Assert.Empty(_world.Read(payload => payload.Profiles));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_new_passphrase_that_is_in_force_has_to_be_kept(bool recover)
    {
        _world.WithVault();
        var replacement = _world.NewSecret();
        BreakWritesOf(_world.Paths.StateDirectory, "vault-generation");

        var changed = await ChangeAsync(recover, replacement);

        Assert.True(_world.Opens(replacement));
        Assert.False(_world.Opens(_world.Passphrase));
        Assert.Equal((ExitCodes.InternalError, ""), (changed.ExitCode, changed.Output));
        Assert.Contains("The new passphrase is in force, so keep it.", changed.Error);
        Assert.DoesNotContain(Repeat, changed.Error);
    }

    [Fact]
    public async Task A_passphrase_that_was_not_changed_stays_in_force()
    {
        _world.WithVault();
        var replacement = _world.NewSecret();
        var repair = BreakWritesOf(_world.Paths.DataDirectory, "identity.age");

        var failed = await ChangeAsync(recover: false, replacement);

        Assert.True(_world.Opens(_world.Passphrase));
        Assert.False(_world.Opens(replacement));
        Assert.Equal(ExitCodes.InternalError, failed.ExitCode);
        Assert.Contains("The passphrase was not changed, so the old one is still in force.", failed.Error);
        Assert.Contains(Repeat, failed.Error);

        repair();
        Assert.Equal(ExitCodes.Success, (await ChangeAsync(recover: false, replacement)).ExitCode);
    }

    /// <summary>By then the vault may be encrypted for nobody but the recovery key, so the message must not name a passphrase.</summary>
    [Fact]
    public async Task A_recovery_that_failed_halfway_can_be_repeated()
    {
        _world.WithVault();
        var replacement = _world.NewSecret();
        var repair = BreakWritesOf(_world.Paths.DataDirectory, "identity.age");

        var failed = await ChangeAsync(recover: true, replacement);

        Assert.Equal(ExitCodes.InternalError, failed.ExitCode);
        Assert.Contains("The vault has no new passphrase yet. The recovery key still opens it.", failed.Error);
        Assert.Contains(Repeat, failed.Error);

        repair();
        Assert.Equal(ExitCodes.Success, (await ChangeAsync(recover: true, replacement)).ExitCode);
        Assert.True(_world.Opens(replacement));
    }

    private Task<CommandResult> ChangeAsync(bool recover, SentinelKey replacement)
    {
        var user = recover
            ? new UserAtTerminal().Types("Recovery key: ", () => _world.RecoveryKey)
            : _world.UserWithPassphrase;
        user.Answers("Generate a strong passphrase", "n").Types("New passphrase: ", replacement).Types("Type it again: ", replacement);
        return recover ? _world.RunAsync(user, "recover") : _world.RunAsync(user, "vault", "change-passphrase");
    }

    private Action BreakWritesOfSettings()
    {
        var directory = Path.GetDirectoryName(_world.Paths.ConfigFile)!;
        Directory.CreateDirectory(directory);
        return BreakWritesOf(directory, Path.GetFileName(_world.Paths.ConfigFile));
    }

    /// <summary>A directory in place of the temporary file makes every write of a file fail like a full disk.</summary>
    /// <returns>Ends the failure.</returns>
    private static Action BreakWritesOf(string directory, string name)
    {
        var obstacle = Path.Combine(directory, name + ".tmp");
        Directory.CreateDirectory(obstacle);
        return () => Directory.Delete(obstacle);
    }
}
