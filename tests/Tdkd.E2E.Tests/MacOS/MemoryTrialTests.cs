using System.Runtime.Versioning;
using Tdkd.E2E.Tests.Support;
using Tdkd.TestSupport;

namespace Tdkd.E2E.Tests.MacOS;

[SupportedOSPlatform("macos")]
public sealed class MemoryTrialTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    public async Task Look(int round)
    {
        var log = TestContext.Current.TestOutputHelper!;
        log.WriteLine($"round {round}");
        using var reader = await MemoryReader.CreateAsync();
        await using var upstream = await SystemOne.StartAsync();
        await using var user = new BrokerSandbox(PublishedBinaries.UnprotectedBroker);
        var key = await user.SetUpWithEndpointAsync(upstream.Origin);
        var daemon = await user.UnlockAsync();
        log.WriteLine($"after unlock {await reader.CountAsync(daemon, key)}");
        Assert.Equal(0, (await user.AskAsync()).ExitCode);
        log.WriteLine($"after ask {await reader.CountAsync(daemon, key)}");
        foreach (var style in new[] { "modified-memory", "modified-memory", "full" })
        {
            var dump = user.TestFile($"core-{style}");
            var result = await ProcessRunner.RunAsync(
                "/usr/bin/xcrun",
                ["lldb", "--batch", "--no-lldbinit", "-p", $"{daemon}", "-o", $"process save-core --style {style} {dump}", "-o", "detach"],
                new ProcessOptions { Timeout = TimeSpan.FromMinutes(3) });
            var size = File.Exists(dump) ? new FileInfo(dump).Length : -1;
            var holds = size >= 0 && LeakScan.IsInLargeFile(key, dump);
            log.WriteLine($"{DateTime.Now:HH:mm:ss.fff} lldb {style}: exit {result.ExitCode}, {size} bytes, key {holds}");
            log.WriteLine(holds ? "" : result.StandardOutput[..Math.Min(result.StandardOutput.Length, 3000)] + result.StandardError);
            File.Delete(dump);
            log.WriteLine($"then {await reader.CountAsync(daemon, key)}");
        }

        log.WriteLine((await ProcessRunner.RunAsync("/usr/bin/vm_stat", [])).StandardOutput);
        log.WriteLine((await ProcessRunner.RunAsync("/usr/bin/vmmap", ["-summary", $"{daemon}"])).StandardOutput);
    }
}
