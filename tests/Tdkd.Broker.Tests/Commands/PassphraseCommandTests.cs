using Tdkd.Contracts;
using Tdkd.TestSupport.Pty;

namespace Tdkd.Broker.Tests.Commands;

/// <summary><c>recover</c> and <c>vault change-passphrase</c>.</summary>
public sealed class PassphraseCommandTests : IDisposable
{
    private const string RecoveryPrompt = "Recovery key: ";
    private const string Generate = "Generate a strong passphrase";
    private const string Choose = "New passphrase: ";
    private const string Repeat = "Type it again: ";

    private readonly CommandWorld _world = new();

    public void Dispose() => _world.Dispose();

    [Fact]
    public async Task Recovery_sets_a_new_passphrase_and_keeps_the_content_and_the_recovery_key()
    {
        _world.WithProfile(CommandWorld.Provider("openrouter", _world.NewSecret()));
        var replacement = _world.NewSecret();
        var user = new UserAtTerminal()
            .Types(RecoveryPrompt, () => $" {_world.RecoveryKey} ") // as pasted with spaces around it
            .Answers(Generate, "n").Types(Choose, replacement).Types(Repeat, replacement);

        var result = await _world.RunAsync(user, "recover");

        Assert.Equal((ExitCodes.Success, ""), (result.ExitCode, result.Error));
        Assert.DoesNotContain(_world.RecoveryKey, result.Everything);
        Assert.True(_world.Opens(replacement));
        Assert.False(_world.Opens(_world.Passphrase));
        Assert.Equal("openrouter", _world.Read(payload => payload.Profiles[0].Bindings[0].Name));
    }

    [Theory]
    [InlineData("AGE-SECRET-KEY-1SAMPLE")]
    [InlineData("")]
    [InlineData("sample")]
    public async Task Something_else_than_the_recovery_key_opens_nothing(string typed)
    {
        _world.WithVault();

        var result = await _world.RunAsync(new UserAtTerminal().Types(RecoveryPrompt, () => typed), "recover");

        Assert.Equal(ExitCodes.WrongUnlockSecret, result.ExitCode);
    }

    [Fact]
    public async Task Changing_the_passphrase_shuts_the_old_one_out()
    {
        _world.WithProfile();
        var user = _world.UserWithPassphrase;
        user.Answers(Generate, "y").Types("Type the passphrase to confirm", () => user.ShownSecrets[0]);

        var result = await _world.RunAsync(user, "vault", "change-passphrase");

        Assert.Equal((ExitCodes.Success, "The vault has a new passphrase."), (result.ExitCode, result.Output.Trim()));
        Assert.DoesNotContain(user.ShownSecrets[0], result.Everything);
        Assert.True(_world.Opens(user.ShownSecrets[0]));
        Assert.False(_world.Opens(_world.Passphrase));
        Assert.Single(_world.Read(payload => payload.Profiles));
    }

    [Fact]
    public async Task Leaving_halfway_keeps_the_old_passphrase()
    {
        _world.WithVault();
        var before = File.ReadAllBytes(_world.VaultFile);

        var changed = await _world.RunAsync(
            _world.UserWithPassphrase.Answers(Generate, "").LeavesAt("Type the passphrase to confirm", isHidden: true),
            "vault", "change-passphrase");
        var recovered = await _world.RunAsync(
            new UserAtTerminal().Types(RecoveryPrompt, () => _world.RecoveryKey).Answers(Generate, "n").LeavesAt(Choose, isHidden: true),
            "recover");

        Assert.Equal((ExitCodes.InvalidUsage, ExitCodes.InvalidUsage), (changed.ExitCode, recovered.ExitCode));
        Assert.Equal(before, File.ReadAllBytes(_world.VaultFile));
        Assert.True(_world.Opens(_world.Passphrase));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Both_commands_work_in_a_terminal(bool redirect)
    {
        Assert.SkipUnless(PtyHarness.IsSupported, "No terminal harness on this system");
        _world.WithVault();
        var (second, third) = (_world.NewSecret(), _world.NewSecret());
        var recoveryFile = _world.PathOf("recovery-key");
        File.WriteAllText(recoveryFile, _world.RecoveryKey);

        var changed = await _world.RunInTerminalAsync(
            redirect,
            [
                _world.TypePassphrase(), PtyStep.TypeText(Generate, "n\n"), _world.TypeSecret(Choose, second),
                _world.TypeSecret(Repeat, second),
            ],
            "vault", "change-passphrase");
        var recovered = await _world.RunInTerminalAsync(
            redirect,
            [
                PtyStep.TypeFile(RecoveryPrompt, recoveryFile), PtyStep.TypeText(Generate, "n\n"),
                _world.TypeSecret(Choose, third), _world.TypeSecret(Repeat, third),
            ],
            "recover");

        Assert.Equal((ExitCodes.Success, ExitCodes.Success), (changed.ExitCode, recovered.ExitCode));
        Assert.Contains("The vault has a new passphrase.", changed.Output);
        Assert.Contains("keep it", recovered.Output);
        Assert.DoesNotContain(_world.RecoveryKey, recovered.Output);
        Assert.True(_world.Opens(third));
    }
}
