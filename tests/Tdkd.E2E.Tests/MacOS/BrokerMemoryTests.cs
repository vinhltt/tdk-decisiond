using System.Diagnostics;
using System.Runtime.Versioning;
using Tdkd.Contracts;
using Tdkd.E2E.Tests.Support;
using Tdkd.TestSupport;

namespace Tdkd.E2E.Tests.MacOS;

/// <summary>
/// Ways to take the key out of a running broker. Each of them first works on a broker without protection, or it would show
/// nothing about the other one.
/// </summary>
[SupportedOSPlatform("macos")]
public sealed class BrokerMemoryTests
{
    public BrokerMemoryTests() => MacRequirements.System();

    [Fact]
    public async Task A_debugger_cannot_attach_to_the_broker()
    {
        using var reader = await MemoryReader.CreateAsync();

        Assert.True(await DebuggerReadsKeyAsync(PublishedBinaries.UnprotectedBroker), "The debugger does not read the key");

        Assert.Null(await DebuggerReadsKeyAsync(PublishedBinaries.Broker));

        // The debugger is told where the key is. A dump would have to be complete, and then it has several gigabytes: the small
        // one that only holds what the process changed leaves out every page that macOS has compressed in the meantime.
        async Task<bool?> DebuggerReadsKeyAsync(string broker)
        {
            await using var upstream = await SystemOne.StartAsync();
            await using var user = new BrokerSandbox(broker);
            var (daemon, key) = await ServeAsync(user, upstream.Origin);
            var copy = user.TestFile("memory");
            var found = await reader.SearchAsync(daemon, key);
            Assert.True(found.Address > 0, $"The key is nowhere in the memory of the broker. {found.Refusal}");
            var place = found.Address;
            await ProcessRunner.RunAsync(
                "/usr/bin/xcrun",
                [
                    "lldb", "--batch", "--no-lldbinit", "-p", $"{daemon}",
                    "-o", $"memory read --binary --outfile {copy} {place} {place + 1024}", "-o", "detach",
                ],
                // A matter of seconds on a machine with little else to do, and of minutes on a busy one.
                new ProcessOptions { Timeout = TimeSpan.FromMinutes(5) });
            Assert.True(BrokerSandbox.IsRunning(daemon), "The debugger ended the broker");
            return File.Exists(copy) ? LeakScan.IsInLargeFile(key, copy) : null;
        }
    }

    /// <summary>
    /// The limit of a broker that runs as the user, written down as a test: nothing in the program can refuse this. It was seen
    /// on machines without the system integrity protection, where every program may debug others. Only the service, which runs
    /// under an account of its own, keeps the key from such a program, and <c>tdkd status</c> says so.
    /// </summary>
    [Fact]
    public async Task A_program_signed_as_a_debugger_still_reads_the_key_of_a_broker_of_the_same_user()
    {
        using var reader = await MemoryReader.CreateAsync();
        await using var upstream = await SystemOne.StartAsync();
        await using var user = new BrokerSandbox();
        var (daemon, key) = await ServeAsync(user, upstream.Origin);

        var found = await reader.SearchAsync(daemon, key);

        Assert.True(
            found.Bytes + found.Text > 0,
            "The system keeps the key from this program now. Correct what the documentation and 'tdkd status' say about macOS. "
            + found.Refusal);
        Assert.Contains("L1 is no boundary", (await user.RunClientAsync("status")).StandardOutput);
    }

    [Fact]
    public async Task A_crash_leaves_no_core_dump_of_the_broker()
    {
        var limit = await ProcessRunner.RunAsync("/bin/sh", ["-c", "ulimit -S -c; test -w /cores"]);
        Requirements.Need(
            limit.ExitCode == 0 && limit.StandardOutput.Trim() != "0", "Needs a machine where this user may leave core dumps");
        await using var upstream = await SystemOne.StartAsync();
        await using var user = new BrokerSandbox();
        await using var unprotected = new BrokerSandbox(PublishedBinaries.UnprotectedBroker);

        // The protected broker crashes first, so its dump would be there by the time the other one is.
        var (daemon, _) = await ServeAsync(user, upstream.Origin);
        await CrashAsync(daemon);
        var (unprotectedDaemon, key) = await ServeAsync(unprotected, upstream.Origin);
        await CrashAsync(unprotectedDaemon);

        var dump = DumpOf(unprotectedDaemon);
        Assert.True(File.Exists(dump), "The system wrote no dump");
        var holdsKey = LeakScan.IsInLargeFile(key, dump);
        File.Delete(dump); // several gigabytes
        Assert.True(holdsKey, "The dump does not hold the key");
        Assert.False(File.Exists(DumpOf(daemon)), "The crash left a dump of the protected broker");
    }

    private static string DumpOf(int process) => $"/cores/core.{process}";

    /// <returns>The daemon and the key, which it has sent to the upstream once.</returns>
    private static async Task<(int Daemon, SentinelKey Key)> ServeAsync(BrokerSandbox user, string origin)
    {
        var key = await user.SetUpWithEndpointAsync(origin);
        var daemon = await user.UnlockAsync();
        Assert.Equal(ExitCodes.Success, (await user.AskAsync()).ExitCode);
        return (daemon, key);
    }

    private static async Task CrashAsync(int process)
    {
        // The runtime handles the first signal and goes on, because it did not fail itself.
        var deadline = Stopwatch.StartNew();
        while (BrokerSandbox.IsRunning(process))
        {
            // The system writes the dump before the process is gone.
            Assert.True(deadline.Elapsed < TimeSpan.FromMinutes(8), "The broker does not crash");
            await BrokerSandbox.SendSignalAsync("SEGV", process);
            await Task.Delay(200, TestContext.Current.CancellationToken);
        }
    }
}
