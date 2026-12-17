using Tdkd.Contracts;
using Tdkd.E2E.Tests.Support;
using Tdkd.TestSupport;

namespace Tdkd.E2E.Tests.Unlock;

/// <summary>An agent has no terminal. No command that takes a secret or changes the vault may work for it.</summary>
public class NoTerminalTests
{
    private static readonly string[][] Commands =
    [
        ["unlock"],
        ["unlock", "--all"],
        ["recover"],
        ["key", "add", "--profile", "sample-dev", "--provider", "openrouter"],
        ["key", "rm", "openrouter", "--profile", "sample-dev"],
        ["key", "list"],
        ["key", "compare", "sample-gw", "--profile", "sample-dev"],
        ["endpoint", "add", "sample-2", "--profile", "sample-dev", "--origin", "https://sample.example", "--format", "systemone",
            "--auth-header", "x-api-key"],
        ["endpoint", "rm", "sample-gw", "--profile", "sample-dev"],
        ["endpoint", "list"],
        ["model", "allow", "--any", "--profile", "sample-dev", "--provider", "sample-gw"],
        ["model", "list", "--profile", "sample-dev"],
        ["budget", "set", "--profile", "sample-dev", "--provider", "sample-gw", "--requests-per-day", "none"],
        ["profile", "add", "sample-2"],
        ["profile", "rm", "sample-dev"],
        ["profile", "list"],
        ["profile", "set-provider", "sample-dev", "sample-gw"],
        ["profile", "set-default", "sample-2"],
        ["profile", "bind", "/", "sample-2"],
        ["vault", "change-passphrase"],
        ["vault", "accept-rollback"],
    ];

    [Fact]
    public async Task Every_command_for_the_user_refuses_and_changes_nothing()
    {
        await using var user = new BrokerSandbox(neverUnlocks: true);
        await user.SetUpWithEndpointAsync("http://127.0.0.1:9");
        var before = Snapshot(user);

        // The right passphrase arrives on standard input, where an agent would put it.
        var typed = string.Concat(Enumerable.Repeat(user.Passphrase.Value + "\n", 4));

        // Unlocking has another reason to refuse on Windows, which this version cannot do yet.
        foreach (var command in Commands.Where(command => command[0] != "unlock" || !OperatingSystem.IsWindows()))
        {
            var result = await user.RunBrokerWithoutTerminalAsync(command, typed);

            var name = string.Join(' ', command);
            Assert.Equal((name, ExitCodes.NoTerminal), (name, result.ExitCode));
            Assert.Contains("needs your terminal", result.StandardError);
        }

        Assert.Equal(before, Snapshot(user));
        Assert.False(File.Exists(user.SocketPath));
        user.AssertNothingLeaked(user.Passphrase);
    }

    [Fact]
    public async Task Setup_refuses_and_creates_no_vault()
    {
        await using var user = new BrokerSandbox(neverUnlocks: true);

        var result = await user.RunBrokerWithoutTerminalAsync(["setup"], "\n\n\n\n");

        Assert.Equal(ExitCodes.NoTerminal, result.ExitCode);
        Assert.False(File.Exists(user.VaultFile));
        Assert.False(File.Exists(user.IdentityFile));
    }

    private static Dictionary<string, string> Snapshot(BrokerSandbox user) => LeakScan.FilesBelow(user.UserDirectory)
        .ToDictionary(file => file, file => Convert.ToHexString(File.ReadAllBytes(file)));
}
