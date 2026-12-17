using Tdkd.Contracts;
using Tdkd.TestSupport.Pty;

namespace Tdkd.Broker.Tests.Commands;

public sealed class SetupCommandTests : IDisposable
{
    private const string Generate = "Generate a strong passphrase";
    private const string Confirm = "Type the passphrase to confirm";
    private const string Choose = "New passphrase: ";
    private const string Repeat = "Type it again: ";
    private const string Recovery = "Create a recovery key?";
    private const string ConfirmRecovery = "Type its last 6 characters";

    private readonly CommandWorld _world = new();

    public void Dispose() => _world.Dispose();

    [Fact]
    public async Task The_generated_passphrase_and_the_recovery_key_are_shown_once_and_both_open_the_vault()
    {
        var user = new UserAtTerminal();
        user.Answers(Generate, "").Types(Confirm, () => user.ShownSecrets[0])
            .Answers(Recovery, "").Types(ConfirmRecovery, () => user.ShownSecrets[1][^6..]);

        var result = await _world.RunAsync(user, "setup");

        Assert.Equal((ExitCodes.Success, ""), (result.ExitCode, result.Error));
        Assert.Equal(2, user.ShownSecrets.Count);
        Assert.DoesNotContain(user.ShownSecrets, secret => result.Everything.Contains(secret, StringComparison.Ordinal));
        Assert.Contains("tdkd-broker profile add", result.Output);
        Assert.True(_world.Opens(user.ShownSecrets[0]));
        _world.Store.OpenWithRecovery(System.Text.Encoding.ASCII.GetBytes(user.ShownSecrets[1])).Dispose();
    }

    [Fact]
    public async Task Nothing_is_written_before_the_user_typed_the_passphrase_back()
    {
        var user = new UserAtTerminal();
        user.Answers(Generate, "y")
            .Types(Confirm, () => "sample")
            .Types(Confirm, () =>
            {
                Assert.False(Directory.Exists(_world.Paths.DataDirectory));
                return user.ShownSecrets[0];
            })
            .Answers(Recovery, "n");

        var result = await _world.RunAsync(user, "setup");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Contains("That is not the passphrase above", user.Screen);
        Assert.Single(user.ShownSecrets);
        Assert.True(_world.Opens(user.ShownSecrets[0]));
    }

    [Fact]
    public async Task A_chosen_passphrase_must_be_strong_and_typed_twice()
    {
        var user = new UserAtTerminal()
            .Answers(Generate, "perhaps").Answers(Generate, "N")
            .Types(Choose, () => "sample passphrase")
            .Types(Choose, () => _world.Passphrase.Value + "\u001b[D")
            .Types(Choose, _world.Passphrase).Types(Repeat, () => "sample")
            .Types(Choose, _world.Passphrase).Types(Repeat, _world.Passphrase)
            .Answers(Recovery, "no");

        var result = await _world.RunAsync(user, "setup");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Contains("Please answer y or n.", user.Screen);
        Assert.Contains("too easy to guess", user.Screen);
        Assert.Contains("arrow key", user.Screen);
        Assert.Contains("The two entries differ", user.Screen);
        Assert.Empty(user.ShownSecrets);
        Assert.True(_world.Opens(_world.Passphrase));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task Leaving_before_the_vault_exists_leaves_nothing(int answered)
    {
        (string Prompt, bool IsHidden, string Text)[] prompts =
        [
            (Generate, false, "n"), (Choose, true, _world.Passphrase.Value), (Repeat, true, _world.Passphrase.Value), (Recovery, false, ""),
        ];
        var user = new UserAtTerminal();
        foreach (var (prompt, isHidden, text) in prompts.Take(answered))
        {
            _ = isHidden ? user.Types(prompt, () => text) : user.Answers(prompt, text);
        }

        user.LeavesAt(prompts[answered].Prompt, prompts[answered].IsHidden);

        var result = await _world.RunAsync(user, "setup");

        Assert.Equal(ExitCodes.InvalidUsage, result.ExitCode);
        Assert.Contains("nothing was changed", result.Error);
        Assert.False(Directory.Exists(_world.Paths.DataDirectory));
    }

    [Fact]
    public async Task A_recovery_key_nobody_confirmed_takes_its_vault_with_it()
    {
        var user = new UserAtTerminal()
            .Answers(Generate, "n").Types(Choose, _world.Passphrase).Types(Repeat, _world.Passphrase)
            .Answers(Recovery, "y").Types(ConfirmRecovery, () => "sample").LeavesAt(ConfirmRecovery, isHidden: true);

        var left = await _world.RunAsync(user, "setup");

        Assert.Equal(ExitCodes.InvalidUsage, left.ExitCode);
        Assert.Contains("Those are not the last characters", user.Screen);
        Assert.False(File.Exists(_world.VaultFile));
        Assert.False(File.Exists(_world.IdentityFile));

        var again = await _world.RunAsync(
            new UserAtTerminal().Answers(Generate, "n").Types(Choose, _world.Passphrase).Types(Repeat, _world.Passphrase)
                .Answers(Recovery, "n"),
            "setup");
        Assert.Equal(ExitCodes.Success, again.ExitCode);
        Assert.True(_world.Opens(_world.Passphrase));
    }

    [Fact]
    public async Task An_existing_vault_is_never_replaced()
    {
        _world.WithVault();
        var before = File.ReadAllBytes(_world.VaultFile);

        var result = await _world.RunAsync(new UserAtTerminal(), "setup");

        Assert.Equal(ExitCodes.InvalidUsage, result.ExitCode);
        Assert.Contains("change-passphrase", result.Error);
        Assert.Equal(before, File.ReadAllBytes(_world.VaultFile));
    }

    [Fact]
    public async Task An_identity_without_its_vault_is_not_overwritten()
    {
        _world.WithVault();
        File.Delete(_world.VaultFile);

        var result = await _world.RunAsync(new UserAtTerminal(), "setup");

        Assert.Equal(ExitCodes.InvalidUsage, result.ExitCode);
        Assert.Contains(_world.IdentityFile, result.Error);
        Assert.True(File.Exists(_world.IdentityFile));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task It_works_in_a_terminal(bool redirect)
    {
        Assert.SkipUnless(PtyHarness.IsSupported, "No terminal harness on this system");

        var (exitCode, output) = await _world.RunInTerminalAsync(
            redirect,
            [
                PtyStep.TypeText(Generate, "n\n"), _world.TypeSecret(Choose, _world.Passphrase),
                _world.TypeSecret(Repeat, _world.Passphrase), PtyStep.TypeText(Recovery, "n\n"),
            ],
            "setup");

        Assert.True(exitCode == ExitCodes.Success, $"setup exited with {exitCode}: {output}");
        Assert.Contains("The vault is ready", output);
        Assert.True(_world.Opens(_world.Passphrase));
    }

    [Theory]
    [InlineData("\u0003")] // Ctrl-C
    [InlineData("\u0004")] // Ctrl-D
    public async Task Stopping_the_program_at_the_recovery_key_removes_the_new_vault(string typed)
    {
        Assert.SkipUnless(PtyHarness.IsSupported, "No terminal harness on this system");

        var (exitCode, _) = await _world.RunInTerminalAsync(
            redirect: false,
            [
                PtyStep.TypeText(Generate, "n\n"), _world.TypeSecret(Choose, _world.Passphrase),
                _world.TypeSecret(Repeat, _world.Passphrase), PtyStep.TypeText(Recovery, "y\n"),
                PtyStep.TypeText(ConfirmRecovery, typed),
            ],
            "setup");

        Assert.NotEqual(ExitCodes.Success, exitCode);
        Assert.False(File.Exists(_world.VaultFile));
        Assert.False(File.Exists(_world.IdentityFile));
    }
}
