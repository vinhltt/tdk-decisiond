using Tdkd.E2E.Tests.Support;
using Tdkd.TestSupport;
using Tdkd.TestSupport.Pty;

namespace Tdkd.E2E.Tests.VaultCli;

/// <summary>
/// Opens the files of a vault with the reference program <c>age</c>, as a user without a working broker would do to get at
/// their keys. The tests skip themselves where it is not installed, unless TDKD_REQUIRE_AGE=1 says that it has to be there.
/// </summary>
[Trait("Category", "AgeInterop")]
public class AgeInteropTests
{
    [Fact]
    public async Task Age_opens_the_vault_with_the_recovery_key()
    {
        Requirements.Age();
        await using var user = new BrokerSandbox(neverUnlocks: true);
        var secrets = await user.SetUpWithGeneratedSecretsAsync();
        var key = await AddKeyAsync(user, user.FileWith(secrets.Passphrase));

        var opened = await user.RunAsync("age", "--decrypt", "--identity", user.FileWith(secrets.RecoveryKey), user.VaultFile);

        Assert.Equal((0, ""), (opened.ExitCode, opened.StandardError));
        Assert.True(key.IsIn(opened.StandardOutput));
    }

    [Fact]
    public async Task Age_opens_the_vault_with_the_passphrase()
    {
        Requirements.Age();
        await using var user = new BrokerSandbox(neverUnlocks: true);
        var secrets = await user.SetUpWithGeneratedSecretsAsync();
        var key = await AddKeyAsync(user, user.FileWith(secrets.Passphrase));
        var identity = user.TestFile("identity");

        var unwrapped = await PtyHarness.RunAsync(new PtyCommand("age", ["--decrypt", "--output", identity, user.IdentityFile])
        {
            Steps = [PtyStep.TypeFile("Enter passphrase: ", user.FileWith(secrets.Passphrase))],
        });
        var opened = await user.RunAsync("age", "--decrypt", "--identity", identity, user.VaultFile);

        Assert.True(unwrapped.ExitCode == 0, unwrapped.Screen);
        Assert.Equal((0, ""), (opened.ExitCode, opened.StandardError));
        Assert.True(key.IsIn(opened.StandardOutput));
    }

    private static async Task<SentinelKey> AddKeyAsync(BrokerSandbox user, string passphraseFile)
    {
        var key = SentinelKey.Create();
        var passphrase = PtyStep.TypeFile(BrokerSandbox.VaultPrompt, passphraseFile);
        BrokerSandbox.AssertSuccess(
            await user.RunBrokerAsync(["profile", "add", BrokerSandbox.Profile], [passphrase]), "profile add");
        BrokerSandbox.AssertSuccess(
            await user.RunBrokerAsync(
                ["key", "add", "--profile", BrokerSandbox.Profile, "--provider", "openrouter"],
                [passphrase, PtyStep.TypeFile("(not shown while you type): ", user.FileWith(key))]),
            "key add");
        return key;
    }
}
