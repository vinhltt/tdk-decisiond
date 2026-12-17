using Tdkd.Contracts;
using Tdkd.E2E.Tests.Support;
using Tdkd.TestSupport.Pty;

namespace Tdkd.E2E.Tests.VaultCli;

/// <summary>
/// Somebody puts an older copy of the vault back. Its passphrase is right, but it brings back a removed endpoint or an old
/// limit, so nothing may use it before the user agreed.
/// </summary>
public class OlderVaultTests
{
    private const string Question = "Did you restore this copy yourself, and do you want to use it? [y/N] ";

    [Fact]
    public async Task An_older_vault_is_used_only_after_the_user_accepts_it()
    {
        await using var upstream = await SystemOne.StartAsync();
        await using var user = new BrokerSandbox();
        var key = await user.SetUpWithEndpointAsync(upstream.Origin);
        var older = await File.ReadAllBytesAsync(user.VaultFile, TestContext.Current.CancellationToken);
        await user.RunVaultCommandAsync(
            ["endpoint", "rm", BrokerSandbox.Endpoint, "--profile", BrokerSandbox.Profile], PtyStep.TypeText("[y/N] ", "y\n"));
        await File.WriteAllBytesAsync(user.VaultFile, older, TestContext.Current.CancellationToken);

        Assert.Equal(ExitCodes.VaultRollback, (await ListAsync(user)).ExitCode);
        Assert.Equal(ExitCodes.VaultRollback, (await user.TryUnlockAsync([])).ExitCode);
        Assert.Equal(ExitCodes.BrokerLocked, (await user.AskAsync()).ExitCode);

        // Without an answer it stays refused.
        Assert.Equal(ExitCodes.InvalidUsage, (await AcceptAsync(user, "n\n")).ExitCode);
        Assert.Equal(ExitCodes.InvalidUsage, (await AcceptAsync(user, "\n")).ExitCode);
        Assert.Equal(ExitCodes.VaultRollback, (await ListAsync(user)).ExitCode);
        Assert.Empty(upstream.Requests);

        BrokerSandbox.AssertSuccess(await AcceptAsync(user, "y\n"), "vault accept-rollback");
        Assert.Contains(BrokerSandbox.Endpoint, (await ListAsync(user)).StandardOutput);
        await user.UnlockAsync();
        Assert.Equal(ExitCodes.Success, (await user.AskAsync()).ExitCode);
        Assert.Equal($"Bearer {key.Value}", Assert.Single(upstream.Requests).Headers["Authorization"]);
        user.AssertNothingLeaked(key, user.Passphrase);
    }

    [Fact]
    public async Task There_is_nothing_to_accept_in_the_newest_vault()
    {
        await using var user = new BrokerSandbox(neverUnlocks: true);
        await user.SetUpAsync();

        var result = await user.RunVaultCommandAsync(["vault", "accept-rollback"]);

        Assert.Contains("There is nothing to accept.", result.StandardOutput);
        Assert.DoesNotContain(Question, result.Screen);
    }

    private static Task<PtyResult> ListAsync(BrokerSandbox user) => user.RunBrokerAsync(
        ["endpoint", "list"], [PtyStep.TypeFile(BrokerSandbox.VaultPrompt, user.PassphraseFile)]);

    private static Task<PtyResult> AcceptAsync(BrokerSandbox user, string answer) => user.RunBrokerAsync(
        ["vault", "accept-rollback"],
        [PtyStep.TypeFile(BrokerSandbox.VaultPrompt, user.PassphraseFile), PtyStep.TypeText(Question, answer)]);
}
