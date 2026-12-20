using Tdkd.Contracts;
using Tdkd.Contracts.Upstream;
using Tdkd.E2E.Tests.Support;
using Tdkd.TestSupport;
using Tdkd.TestSupport.Pty;

namespace Tdkd.E2E.Tests.VaultCli;

/// <summary>What the commands for keys, models and defaults show and change.</summary>
public class SettingsTests
{
    private const string SecondEndpoint = "sample-gw-2";

    [Fact]
    public async Task A_key_is_recognized_by_its_hint_and_by_typing_it_again()
    {
        await using var upstream = await SystemOne.StartAsync();
        await using var user = new BrokerSandbox(neverUnlocks: true);
        var key = await user.SetUpWithEndpointAsync(upstream.Origin);
        var other = await user.AddEndpointAsync(BrokerSandbox.Profile, SecondEndpoint, upstream.Origin);

        var list = await user.RunVaultCommandAsync(["key", "list"]);
        var same = await CompareAsync(user, user.FileWith(key));
        var different = await CompareAsync(user, user.FileWith(other));

        // What Windows writes to a file uses the code page of the console, which may lack this character.
        var hidden = OperatingSystem.IsWindows() ? "" : "sk-sample-\u2026";
        Assert.Contains($"{hidden}{key.Value[^4..]}", list.StandardOutput);
        Assert.Contains($"{hidden}{other.Value[^4..]}", list.StandardOutput);
        Assert.Contains("The keys match.", same.StandardOutput);
        Assert.Contains("The keys do not match.", different.StandardOutput);

        // The hint shows four characters and not one more.
        Assert.DoesNotContain(key.Value[^5..], user.Printed);
        user.AssertNothingLeaked(key, other, user.Passphrase);
    }

    [Fact]
    public async Task Only_allowed_models_are_asked_until_the_list_is_dropped()
    {
        await using var upstream = await SystemOne.StartAsync();
        await using var user = new BrokerSandbox();
        await user.SetUpWithEndpointAsync(upstream.Origin);
        await user.RunVaultCommandAsync(["model", "allow", "sample-1", "sample-2", .. Binding]);
        await user.UnlockAsync();

        Assert.Equal(ExitCodes.Success, (await user.AskAsync("--model", "sample-2")).ExitCode);
        var refused = await user.AskAsync("--model", "sample-3");
        Assert.Equal(ExitCodes.NotAllowed, refused.ExitCode);
        Assert.Equal(ExitCodes.NotAllowed, (await user.AskAsync("--model", "Sample-1")).ExitCode);
        Assert.Single(upstream.Requests);

        await user.RunVaultCommandAsync(["model", "allow", "--any", .. Binding]);
        Assert.Equal(ExitCodes.NotAllowed, (await user.AskAsync("--model", "sample-3")).ExitCode);
        await user.UnlockAsync();
        Assert.Equal(ExitCodes.Success, (await user.AskAsync("--model", "sample-3")).ExitCode);
        Assert.Equal(2, upstream.Requests.Count);
    }

    [Fact]
    public async Task The_defaults_decide_which_key_is_used()
    {
        const string otherProfile = "sample-work";
        await using var upstream = await SystemOne.StartAsync();
        await using var user = new BrokerSandbox();
        var first = await user.SetUpWithEndpointAsync(upstream.Origin);
        var second = await user.AddEndpointAsync(BrokerSandbox.Profile, SecondEndpoint, upstream.Origin);
        await user.AddProfileAsync(otherProfile);
        var third = await user.AddEndpointAsync(otherProfile, BrokerSandbox.Endpoint, upstream.Origin);

        await user.UnlockAsync("--all");
        await user.AskAsync("--profile", BrokerSandbox.Profile);
        await user.RunVaultCommandAsync(["profile", "set-provider", BrokerSandbox.Profile, SecondEndpoint]);
        await user.UnlockAsync("--all");
        foreach (var profile in new[] { BrokerSandbox.Profile, otherProfile })
        {
            BrokerSandbox.AssertSuccess(await user.RunBrokerAsync(["profile", "set-default", profile], []), "profile set-default");
            await user.AskAsync();
        }

        Assert.Equal(
            [$"Bearer {first.Value}", $"Bearer {second.Value}", $"Bearer {third.Value}"],
            upstream.Requests.Select(request => request.Headers["Authorization"]));
        user.AssertNothingLeaked(first, second, third);
    }

    [Fact]
    public async Task No_command_shows_or_stores_a_recipient_of_the_vault()
    {
        await using var upstream = await SystemOne.StartAsync();
        await using var user = new BrokerSandbox();
        var secrets = await user.SetUpWithGeneratedSecretsAsync();
        var recovered = await user.RunBrokerAsync(
            ["recover"],
            [
                PtyStep.TypeFile("Recovery key: ", user.FileWith(secrets.RecoveryKey)),
                PtyStep.TypeText("Generate a strong passphrase for you? [Y/n] ", "n\n"),
                PtyStep.TypeFile("New passphrase: ", user.PassphraseFile),
                PtyStep.TypeFile("Type it again: ", user.PassphraseFile),
            ]);
        BrokerSandbox.AssertSuccess(recovered, "recover");
        await user.AddProfileAsync(BrokerSandbox.Profile);
        await user.AddEndpointAsync(BrokerSandbox.Profile, BrokerSandbox.Endpoint, upstream.Origin);
        foreach (string[] command in new string[][]
        {
            ["profile", "list"], ["endpoint", "list"], ["key", "list"], ["model", "list"], ["model", "allow", "--any", .. Binding],
            ["budget", "set", .. Binding, "--requests-per-day", "5"], ["vault", "accept-rollback"],
        })
        {
            await user.RunVaultCommandAsync(command);
        }

        await user.UnlockAsync();
        await user.AskAsync();
        await user.RunClientAsync("status");
        await user.RunClientAsync("models");
        await user.LockAsync();
        await user.RunBrokerAsync(["--help"], []);
        await user.TryUnlockAsync(["--profile", "sample-unknown"]);
        await RunCommandsThatChangeTheVaultAsync(user);

        // With a recipient, anyone could write a vault that opens with the passphrase of the user.
        const string recipientStart = "age1";
        var shown = secrets.Setup.Screen + secrets.Setup.StandardOutput + secrets.Setup.StandardError + user.Printed;
        Assert.DoesNotContain(recipientStart, shown, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(user.ConfigFile, user.FilesWithText("sample"));
        Assert.Contains(user.AuditLog, user.FilesWithText(BrokerSandbox.Profile));

        // The vault itself is random text in base64, where these characters may stand by chance.
        Assert.Empty(user.FilesWithText(recipientStart).Except([user.VaultFile, user.IdentityFile]));
    }

    private static string[] Binding => ["--profile", BrokerSandbox.Profile, "--provider", BrokerSandbox.Endpoint];

    private static Task<PtyResult> CompareAsync(BrokerSandbox user, string keyFile) => user.RunVaultCommandAsync(
        ["key", "compare", BrokerSandbox.Endpoint, "--profile", BrokerSandbox.Profile], TypeKey(keyFile));

    private static PtyStep TypeKey(string keyFile) => PtyStep.TypeFile("(not shown while you type): ", keyFile);

    private static async Task RunCommandsThatChangeTheVaultAsync(BrokerSandbox user)
    {
        const string secondProfile = "sample-2";
        var key = user.FileWith(SentinelKey.Create());
        var passphrase = user.FileWith(SentinelKey.Create());
        var agree = PtyStep.TypeText("[y/N] ", "y\n");

        await user.RunVaultCommandAsync(
            ["key", "add", "--profile", BrokerSandbox.Profile, "--provider", ProviderNames.OpenRouter], TypeKey(key));
        await CompareAsync(user, key);
        await user.RunVaultCommandAsync(["model", "allow", "sample-1", .. Binding]);
        await user.RunVaultCommandAsync(["model", "rm", "sample-1", .. Binding]);
        await user.RunVaultCommandAsync(["profile", "set-provider", BrokerSandbox.Profile, ProviderNames.OpenRouter]);
        await user.RunVaultCommandAsync(["key", "rm", ProviderNames.OpenRouter, "--profile", BrokerSandbox.Profile], agree);
        await user.RunVaultCommandAsync(["endpoint", "rm", BrokerSandbox.Endpoint, "--profile", BrokerSandbox.Profile], agree);
        await user.AddProfileAsync(secondProfile);
        foreach (string[] command in new string[][]
        {
            ["profile", "set-default", secondProfile], ["profile", "bind", user.UserDirectory, secondProfile],
        })
        {
            BrokerSandbox.AssertSuccess(await user.RunBrokerAsync(command, []), string.Join(' ', command));
        }

        await user.RunVaultCommandAsync(["profile", "rm", secondProfile], agree);
        await user.RunVaultCommandAsync(
            ["vault", "change-passphrase"],
            PtyStep.TypeText("Generate a strong passphrase for you? [Y/n] ", "n\n"),
            PtyStep.TypeFile("New passphrase: ", passphrase),
            PtyStep.TypeFile("Type it again: ", passphrase));
    }
}
