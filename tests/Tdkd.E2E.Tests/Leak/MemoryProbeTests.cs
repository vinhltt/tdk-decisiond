using Tdkd.E2E.Tests.Support;
using Tdkd.TestSupport;
using Tdkd.TestSupport.Memory;

namespace Tdkd.E2E.Tests.Leak;

/// <summary>Another program of the same user tries to take the key out of the running broker.</summary>
[Trait("OnlyOn", "Linux")]
public class MemoryProbeTests
{
    public MemoryProbeTests() => Requirements.Linux("These are the ways of Linux. Those of Windows and macOS have their own tests");

    [Fact]
    public async Task Every_way_to_read_the_memory_or_the_environment_is_refused()
    {
        var report = await ProbeAsync(broker: null);

        Assert.All(DaemonProbe.All, probe => Assert.True(report.Of(probe).Refused, report.Of(probe).ToString()));
        Assert.Equal(0UL, report.SoftCoreLimit);
    }

    /// <summary>Without this, the test above could pass because the probes do not work.</summary>
    [Fact]
    public async Task The_same_probes_take_the_key_out_of_a_broker_without_protection()
    {
        var report = await ProbeAsync(PublishedBinaries.UnprotectedBroker);

        Assert.All(DaemonProbe.All, probe => Assert.True(report.Of(probe).Found, report.Of(probe).ToString()));
        Assert.NotEqual(0UL, report.SoftCoreLimit);
    }

    private static async Task<DaemonProbeReport> ProbeAsync(string? broker)
    {
        await using var upstream = await SystemOne.StartAsync();
        await using var user = new BrokerSandbox(broker);
        var key = await user.SetUpWithEndpointAsync(upstream.Origin);

        var report = await user.UnlockAndProbeAsync(key, marker: SentinelKey.Create());

        // The daemon really held the key when it was probed.
        Assert.Equal($"Bearer {key.Value}", Assert.Single(upstream.Requests).Headers["Authorization"]);
        TestContext.Current.SendDiagnosticMessage(
            $"ptrace_scope={report.PtraceScope} {string.Join("; ", report.Outcomes)}");
        return report;
    }
}
