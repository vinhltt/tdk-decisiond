using Tdkd.Contracts;
using Tdkd.Contracts.Protocol;
using Tdkd.E2E.Tests.Support;
using Tdkd.TestSupport;
using Tdkd.TestSupport.Pty;
using Tdkd.TestSupport.Windows;

namespace Tdkd.E2E.Tests.Unlock;

public class UnlockTests
{
    [Fact]
    public async Task Unlock_shows_where_the_keys_go_and_returns_while_the_daemon_serves()
    {
        await using var upstream = await SystemOne.StartAsync();
        await using var user = new BrokerSandbox();
        var key = await user.SetUpWithEndpointAsync(upstream.Origin);

        var unlocked = await user.TryUnlockAsync([]);

        BrokerSandbox.AssertSuccess(unlocked, "unlock");
        Assert.Contains($"{BrokerSandbox.Endpoint}  {upstream.Origin}  key from the vault  no daily budget", unlocked.Screen);
        Assert.Contains("Unlocked 1 profile(s)", unlocked.Screen);
        var status = (await user.RunClientAsync("status")).StandardOutput;
        Assert.Contains("L1", status);
        Assert.Equal(OperatingSystem.IsWindows(), status.Contains("L1 is no boundary", StringComparison.Ordinal));
        Assert.Equal(ExitCodes.Success, (await user.AskAsync()).ExitCode);
        Assert.Equal($"Bearer {key.Value}", Assert.Single(upstream.Requests).Headers["Authorization"]);
    }

    /// <summary>Every client is a program of its own, as when several agents ask at the same moment.</summary>
    [Fact]
    public async Task Many_clients_at_once_are_all_answered()
    {
        const int clients = 32;
        await using var upstream = await SystemOne.StartAsync();
        await using var user = new BrokerSandbox();
        await user.SetUpWithEndpointAsync(upstream.Origin);
        var daemon = await user.UnlockAsync();

        var answers = await Task.WhenAll(Enumerable.Range(0, clients).Select(_ => user.AskAsync()));

        Assert.All(answers, answer => Assert.Equal((ExitCodes.Success, ""), (answer.ExitCode, answer.StandardError)));
        Assert.Equal(clients, upstream.Requests.Count);
        Assert.True(BrokerSandbox.IsRunning(daemon));
    }

    /// <summary>A shell pipeline or a secret manager takes the streams, but the user is still at the terminal.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Secrets_are_typed_at_the_terminal_whether_or_not_the_streams_are_redirected(bool redirected)
    {
        await using var user = new BrokerSandbox();
        await user.SetUpAsync();

        var result = await PtyHarness.RunAsync(new PtyCommand(user.Broker, ["profile", "add", "sample-dev"])
        {
            Environment = user.Environment,
            Steps = [PtyStep.TypeFile(BrokerSandbox.VaultPrompt, user.PassphraseFile)],
            RedirectStandardStreams = redirected,
        });

        BrokerSandbox.AssertSuccess(result, "profile add");
        Assert.Contains("Added profile sample-dev.", redirected ? result.StandardOutput : result.Screen);
        Assert.Equal(redirected, !result.Screen.Contains("Added profile", StringComparison.Ordinal));
        Assert.False(user.Passphrase.IsIn(result.Screen + result.StandardOutput + result.StandardError));
    }

    [Fact]
    public async Task A_wrong_passphrase_or_an_interruption_starts_no_daemon()
    {
        // The name tells the processes of this test from those of the others.
        var profile = $"sample-{Guid.NewGuid():N}";
        await using var user = new BrokerSandbox();
        await user.SetUpAsync();
        await user.AddProfileAsync(profile);
        string[] command = ["unlock", "--profile", profile];

        var wrong = await user.RunBrokerAsync(
            command, [PtyStep.TypeFile(BrokerSandbox.VaultPrompt, user.FileWith(SentinelKey.Create()))]);
        var interrupted = await user.RunBrokerAsync(command, [PtyStep.TypeText(BrokerSandbox.VaultPrompt, "\u0003")]);

        Assert.Equal(ExitCodes.WrongUnlockSecret, wrong.ExitCode);
        Assert.NotEqual(ExitCodes.Success, interrupted.ExitCode);
        Assert.False(user.IsAddressTaken);
        await WaitUntilNoProcessIsLeftAsync(user.Broker, profile);
        Assert.Equal(ExitCodes.BrokerLocked, (await user.AskAsync("--profile", profile)).ExitCode);
    }

    [Fact]
    public async Task Unlocking_another_profile_keeps_the_first_one_and_its_budget_in_a_new_process()
    {
        await using var upstream = await SystemOne.StartAsync();
        await using var user = new BrokerSandbox();
        await user.SetUpWithEndpointAsync(upstream.Origin);
        await user.AddProfileAsync("sample-work");
        await user.AddEndpointAsync("sample-work", BrokerSandbox.Endpoint, upstream.Origin);
        var first = await user.UnlockAsync("--profile", BrokerSandbox.Profile);
        Assert.Equal(ExitCodes.Success, (await user.AskAsync()).ExitCode);

        var again = await user.TryUnlockAsync(["--profile", "sample-work"], PtyStep.TypeText("[y/N] ", "y\n"));

        BrokerSandbox.AssertSuccess(again, "unlock");
        Assert.Contains($"reports these other profiles as unlocked: {BrokerSandbox.Profile}.", again.Screen);
        await BrokerSandbox.WaitForEndAsync(first);
        using var connection = user.Connect();
        var status = await connection.GetStatusAsync();
        Assert.Equal([BrokerSandbox.Profile, "sample-work"], status.Profiles.Select(profile => profile.Name).Order());
        Assert.Equal(
            (1, SystemOne.InputTokens),
            (UsageOf(status, BrokerSandbox.Profile).RequestsUsed, UsageOf(status, BrokerSandbox.Profile).InputTokensUsed));
        Assert.Equal(ExitCodes.Success, (await user.AskAsync("--profile", BrokerSandbox.Profile)).ExitCode);
        Assert.Equal(ExitCodes.Success, (await user.AskAsync("--profile", "sample-work")).ExitCode);
    }

    [Theory]
    [InlineData(null, BrokerDaemonEnd.Lock)]
    [InlineData("TERM", BrokerDaemonEnd.Signal)]
    [InlineData("INT", BrokerDaemonEnd.Signal)]
    [InlineData("HUP", BrokerDaemonEnd.Signal)]
    public async Task Lock_and_every_ending_signal_stop_the_daemon_and_free_the_address(string? signal, string reason)
    {
        Assert.SkipWhen(
            OperatingSystem.IsWindows() && signal is not null,
            "Windows sends these signals only through a console, and the daemon has left the console");
        await using var upstream = await SystemOne.StartAsync();
        await using var user = new BrokerSandbox();
        await user.SetUpWithEndpointAsync(upstream.Origin);
        var daemon = await user.UnlockAsync();

        // An agent may lock at any time, so this needs no terminal.
        await (signal is null ? user.LockAsync() : BrokerSandbox.SendSignalAsync(signal, daemon));

        await BrokerSandbox.WaitForEndAsync(daemon);
        Assert.False(user.IsAddressTaken);
        Assert.Contains($"\"event\":\"stopped\",\"error\":\"{reason}\"", SharedFile.ReadLines(user.AuditLog).Last());
        Assert.Equal(ExitCodes.BrokerLocked, (await user.AskAsync()).ExitCode);
        Assert.Empty(upstream.Requests);
    }

    /// <summary>
    /// The one that loses the address must not stay behind with keys that no lock reaches. It would end by itself after a few
    /// seconds, so this asks before that.
    /// </summary>
    [Fact]
    public async Task Unlocks_at_the_same_moment_leave_one_daemon()
    {
        Requirements.Linux("Only one program can create the pipe on Windows");
        var profile = $"sample-{Guid.NewGuid():N}";
        await using var user = new BrokerSandbox();
        await user.SetUpAsync();
        await user.AddProfileAsync(profile);

        PtyResult[] unlocked;
        try
        {
            unlocked = await Task.WhenAll(
                Enumerable.Range(0, 3).Select(_ => user.UnlockNextToOthersAsync("--profile", profile)));
        }
        finally
        {
            user.EndWithSandbox(Brokers());
        }

        Assert.All(unlocked, result => BrokerSandbox.AssertSuccess(result, "unlock"));
        await WaitUntilBrokersAreLeftAsync(1);
        await user.LockAsync();
        await WaitUntilBrokersAreLeftAsync(0);

        async Task WaitUntilBrokersAreLeftAsync(int count)
        {
            var waiting = System.Diagnostics.Stopwatch.StartNew();
            while (Brokers() is var left && left.Length != count)
            {
                Assert.True(
                    waiting.Elapsed < TimeSpan.FromSeconds(3), $"{left.Length} brokers are running instead of {count}");
                await Task.Delay(20, TestContext.Current.CancellationToken);
            }
        }

        // Found by their command line, which has the name of the profile. That also finds a broker that lost the address.
        int[] Brokers() =>
        [
            .. Directory.EnumerateDirectories("/proc")
                .Where(process => CommandLineOf(process).Contains(profile, StringComparison.Ordinal))
                .Select(process => int.Parse(Path.GetFileName(process), System.Globalization.CultureInfo.InvariantCulture))
                .Where(BrokerSandbox.IsRunning),
        ];
    }

    /// <summary>The key is in the headers of such a request, so the broker has not stopped using it before the request ends.</summary>
    [Fact]
    public async Task Lock_ends_a_request_that_waits_for_its_provider()
    {
        await using var upstream = await SystemOne.StartAsync();
        upstream.Respond = _ => SystemOne.Noul() with { Delay = TimeSpan.FromMinutes(5) };
        await using var user = new BrokerSandbox();
        await user.SetUpWithEndpointAsync(upstream.Origin);
        var daemon = await user.UnlockAsync();
        var waiting = user.AskAsync();
        while (upstream.Requests.Count == 0)
        {
            Assert.False(waiting.IsCompleted, "The question ended before it reached the provider");
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }

        var locking = System.Diagnostics.Stopwatch.StartNew();
        await user.LockAsync();
        await BrokerSandbox.WaitForEndAsync(daemon);

        // A broker that let the request go on would wait five seconds for it.
        Assert.True(locking.Elapsed < TimeSpan.FromSeconds(4), $"The broker needed {locking.Elapsed} to stop");
        Assert.Equal(ExitCodes.BrokerLocked, (await waiting).ExitCode);
    }

    /// <summary>
    /// The client cannot know whether the provider has worked on the question already, so it can be paid for twice. The budget
    /// counts both, and the documentation says so.
    /// </summary>
    [Fact]
    public async Task A_question_that_waits_during_a_second_unlock_is_sent_again_and_counted_twice()
    {
        await using var upstream = await SystemOne.StartAsync();
        var isFirst = 1;
        upstream.Respond = _ => Interlocked.Exchange(ref isFirst, 0) == 1
            ? SystemOne.Noul() with { Delay = TimeSpan.FromMinutes(5) }
            : SystemOne.Noul();
        await using var user = new BrokerSandbox();
        await user.SetUpWithEndpointAsync(upstream.Origin);
        var first = await user.UnlockAsync();
        var waiting = user.AskAsync();
        while (upstream.Requests.Count == 0)
        {
            Assert.False(waiting.IsCompleted, "The question ended before it reached the provider");
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }

        var second = await user.UnlockAsync();

        Assert.NotEqual(first, second);
        await BrokerSandbox.WaitForEndAsync(first);
        Assert.Equal(ExitCodes.Success, (await waiting).ExitCode);
        Assert.Equal(2, upstream.Requests.Count);
        using var connection = user.Connect();
        Assert.Equal(2, UsageOf(await connection.GetStatusAsync(), BrokerSandbox.Profile).RequestsUsed);
    }

    private static BudgetStatus UsageOf(BrokerStatus status, string profile) =>
        status.Profiles.Single(candidate => candidate.Name == profile).Bindings.Single().Budget;

    /// <summary>
    /// The command line of a process stays readable on Linux when its memory is not. On Windows it does not, but no other
    /// test runs the program at the same time there.
    /// </summary>
    private static async Task WaitUntilNoProcessIsLeftAsync(string broker, string profile)
    {
        for (var attempt = 0; attempt < 250; attempt++)
        {
            var isAnyLeft = OperatingSystem.IsWindows()
                ? ProcessProbe.RunningFrom(broker).Count > 0
                : Directory.EnumerateDirectories("/proc")
                    .Any(process => CommandLineOf(process).Contains(profile, StringComparison.Ordinal));
            if (!isAnyLeft)
            {
                return;
            }

            await Task.Delay(20);
        }

        Assert.Fail("A process of the failed unlock is still running");
    }

    private static string CommandLineOf(string process)
    {
        try
        {
            return File.ReadAllText(Path.Combine(process, "cmdline"));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }

    /// <summary>The words the audit log uses.</summary>
    private static class BrokerDaemonEnd
    {
        public const string Lock = "lock";
        public const string Signal = "signal";
    }
}
