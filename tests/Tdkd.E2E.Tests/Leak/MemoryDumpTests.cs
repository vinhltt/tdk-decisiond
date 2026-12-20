using System.Diagnostics;
using Tdkd.E2E.Tests.Support;
using Tdkd.TestSupport;

namespace Tdkd.E2E.Tests.Leak;

/// <summary>
/// Programs that write the whole memory of a process to a file. Each of them first dumps a broker without protection, and
/// the key has to be in that file.
/// </summary>
[Trait("OnlyOn", "Linux")]
public class MemoryDumpTests
{
    public MemoryDumpTests() => Requirements.Linux("These are the tools of Linux. Those of Windows and macOS have their own tests");

    [Fact]
    [Trait("Category", "NeedsGcore")]
    public async Task A_debugger_cannot_dump_the_broker()
    {
        var debugger = Requirements.Program("gdb");

        Assert.True(await DumpHoldsKeyAsync(PublishedBinaries.UnprotectedBroker), "The debugger does not dump the key");

        Assert.Null(await DumpHoldsKeyAsync(PublishedBinaries.Broker));

        async Task<bool?> DumpHoldsKeyAsync(string broker)
        {
            await using var upstream = await SystemOne.StartAsync();
            await using var user = new BrokerSandbox(broker);
            var key = await user.SetUpWithEndpointAsync(upstream.Origin);
            var dump = user.TestFile("core");
            var report = await user.UnlockAndProbeAsync(key, marker: SentinelKey.Create(), debugger, dump);
            Assert.True(BrokerSandbox.IsRunning(report.DaemonProcessId));
            return File.Exists(dump) ? LeakScan.IsInLargeFile(key, dump) : null;
        }
    }

    /// <summary>Needs the crash handler of systemd, and an administrator to ask it for the dumps.</summary>
    [Fact]
    [Trait("Category", "NeedsAdministrator")]
    public async Task A_crash_leaves_no_dump_of_the_broker()
    {
        Requirements.Need(
            (await File.ReadAllTextAsync("/proc/sys/kernel/core_pattern", TestContext.Current.CancellationToken))
                .Contains("systemd-coredump", StringComparison.Ordinal),
            "Needs systemd-coredump as the crash handler");
        Requirements.Need(
            (await ProcessRunner.RunAsync("sudo", ["-n", "true"])).ExitCode == 0, "Needs sudo without a password");
        await using var upstream = await SystemOne.StartAsync();
        await using var user = new BrokerSandbox();
        await using var unprotected = new BrokerSandbox(PublishedBinaries.UnprotectedBroker);

        // The protected broker crashes first, so its dump would be there by the time the other one is.
        var daemon = await CrashAsync(user, await user.SetUpWithEndpointAsync(upstream.Origin));
        var key = await unprotected.SetUpWithEndpointAsync(upstream.Origin);
        var unprotectedDaemon = await CrashAsync(unprotected, key);

        var dump = unprotected.TestFile("core");
        Assert.True(await TakeDumpAsync(unprotectedDaemon, dump, TimeSpan.FromMinutes(2)), "The crash handler took no dump");
        Assert.True(LeakScan.IsInLargeFile(key, dump), "The dump does not hold the key");
        Assert.False(await TakeDumpAsync(daemon, user.TestFile("core"), TimeSpan.FromSeconds(5)));
    }

    /// <returns>The id that the daemon had.</returns>
    private static async Task<int> CrashAsync(BrokerSandbox user, SentinelKey key)
    {
        var daemon = (await user.UnlockAndProbeAsync(key, marker: SentinelKey.Create())).DaemonProcessId;

        // The runtime handles the first signal and goes on, because it did not fail itself.
        var deadline = Stopwatch.StartNew();
        while (BrokerSandbox.IsRunning(daemon))
        {
            Assert.True(deadline.Elapsed < TimeSpan.FromSeconds(60), "The broker does not crash");
            await BrokerSandbox.SendSignalAsync("SEGV", daemon);
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }

        return daemon;
    }

    /// <returns>False when the crash handler has no dump of the process within the time.</returns>
    private static async Task<bool> TakeDumpAsync(int process, string file, TimeSpan patience)
    {
        var waited = Stopwatch.StartNew();
        do
        {
            // The shell opens the file, so it belongs to this user.
            var result = await ProcessRunner.RunAsync(
                "/bin/sh", ["-c", "sudo -n coredumpctl dump \"$1\" >\"$2\"", "sh", $"{process}", file]);
            if (result.ExitCode == 0 && new FileInfo(file).Length > 0)
            {
                return true;
            }

            await Task.Delay(500);
        }
        while (waited.Elapsed < patience);

        return false;
    }
}
