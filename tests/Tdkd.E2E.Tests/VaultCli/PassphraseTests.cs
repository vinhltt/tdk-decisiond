using Tdkd.Contracts;
using Tdkd.E2E.Tests.Support;
using Tdkd.TestSupport;
using Tdkd.TestSupport.Pty;

namespace Tdkd.E2E.Tests.VaultCli;

/// <summary>Who can open the vault: the passphrase, the recovery key, and what becomes of them when one is replaced.</summary>
public class PassphraseTests
{
    private const string RecoveryPrompt = "Recovery key: ";

    [Fact]
    public async Task Generated_secrets_open_the_vault_and_are_shown_only_on_the_terminal()
    {
        await using var user = new BrokerSandbox(neverUnlocks: true);
        var secrets = await user.SetUpWithGeneratedSecretsAsync();

        var opened = await OpenAsync(user, user.FileWith(secrets.Passphrase));

        Assert.Equal(ExitCodes.Success, opened.ExitCode);
        Assert.StartsWith("AGE-SECRET-KEY-1", secrets.RecoveryKey);
        foreach (var secret in new[] { secrets.Passphrase, secrets.RecoveryKey })
        {
            Assert.DoesNotContain(secret, secrets.Setup.StandardOutput + secrets.Setup.StandardError + user.Printed);
            Assert.Empty(user.FilesWithText(secret));
        }
    }

    [Fact]
    public async Task The_recovery_key_replaces_a_forgotten_passphrase()
    {
        await using var user = new BrokerSandbox(neverUnlocks: true);
        var secrets = await user.SetUpWithGeneratedSecretsAsync();
        var recoveryKey = user.FileWith(secrets.RecoveryKey);
        var added = await user.RunBrokerAsync(
            ["profile", "add", BrokerSandbox.Profile], [PtyStep.TypeFile(BrokerSandbox.VaultPrompt, user.FileWith(secrets.Passphrase))]);
        BrokerSandbox.AssertSuccess(added, "profile add");

        var recovered = await RecoverAsync(user, recoveryKey, user.PassphraseFile);

        BrokerSandbox.AssertSuccess(recovered, "recover");
        Assert.Equal(ExitCodes.WrongUnlockSecret, (await OpenAsync(user, user.FileWith(secrets.Passphrase))).ExitCode);
        Assert.Contains(BrokerSandbox.Profile, (await OpenAsync(user, user.PassphraseFile)).StandardOutput);

        // It can be forgotten a second time.
        var another = SentinelKey.Create();
        BrokerSandbox.AssertSuccess(await RecoverAsync(user, recoveryKey, user.FileWith(another)), "the second recover");
        Assert.Contains(BrokerSandbox.Profile, (await OpenAsync(user, user.FileWith(another))).StandardOutput);
        user.AssertNothingLeaked(user.Passphrase, another);
        Assert.DoesNotContain(secrets.RecoveryKey, user.Printed);
    }

    [Fact]
    public async Task A_wrong_recovery_key_changes_nothing()
    {
        await using var user = new BrokerSandbox(neverUnlocks: true);
        await using var stranger = new BrokerSandbox(neverUnlocks: true);
        var secrets = await user.SetUpWithGeneratedSecretsAsync();
        var ofStranger = await stranger.SetUpWithGeneratedSecretsAsync();
        var before = await File.ReadAllBytesAsync(user.IdentityFile, TestContext.Current.CancellationToken);

        foreach (var wrong in new[] { ofStranger.RecoveryKey, secrets.RecoveryKey[..^1], "sample" })
        {
            var result = await user.RunBrokerAsync(["recover"], [PtyStep.TypeFile(RecoveryPrompt, user.FileWith(wrong))]);

            Assert.Equal(ExitCodes.WrongUnlockSecret, result.ExitCode);
            Assert.DoesNotContain(wrong, result.Screen + result.StandardOutput + result.StandardError);
        }

        Assert.Equal(before, await File.ReadAllBytesAsync(user.IdentityFile, TestContext.Current.CancellationToken));
        Assert.Equal(ExitCodes.Success, (await OpenAsync(user, user.FileWith(secrets.Passphrase))).ExitCode);
    }

    [Fact]
    public async Task A_new_passphrase_replaces_the_old_one_and_leaves_the_broker_running()
    {
        await using var upstream = await SystemOne.StartAsync();
        await using var user = new BrokerSandbox();
        var key = await user.SetUpWithEndpointAsync(upstream.Origin);
        var daemon = await user.UnlockAsync();
        var passphrase = SentinelKey.Create();

        await user.RunVaultCommandAsync(["vault", "change-passphrase"], Choose(user.FileWith(passphrase)));

        Assert.Equal(ExitCodes.WrongUnlockSecret, (await OpenAsync(user, user.PassphraseFile)).ExitCode);
        var opened = await OpenAsync(user, user.FileWith(passphrase));
        Assert.Contains(BrokerSandbox.Profile, opened.StandardOutput);
        Assert.Equal(ExitCodes.Success, (await user.AskAsync()).ExitCode);
        Assert.True(BrokerSandbox.IsRunning(daemon));
        Assert.Equal($"Bearer {key.Value}", Assert.Single(upstream.Requests).Headers["Authorization"]);
        user.AssertNothingLeaked(key, user.Passphrase, passphrase);
    }

    private static Task<PtyResult> OpenAsync(BrokerSandbox user, string passphraseFile) =>
        user.RunBrokerAsync(["profile", "list"], [PtyStep.TypeFile(BrokerSandbox.VaultPrompt, passphraseFile)]);

    private static Task<PtyResult> RecoverAsync(BrokerSandbox user, string recoveryKeyFile, string newPassphraseFile) =>
        user.RunBrokerAsync(["recover"], [PtyStep.TypeFile(RecoveryPrompt, recoveryKeyFile), .. Choose(newPassphraseFile)]);

    private static PtyStep[] Choose(string passphraseFile) =>
    [
        PtyStep.TypeText("Generate a strong passphrase for you? [Y/n] ", "n\n"),
        PtyStep.TypeFile("New passphrase: ", passphraseFile),
        PtyStep.TypeFile("Type it again: ", passphraseFile),
    ];
}
