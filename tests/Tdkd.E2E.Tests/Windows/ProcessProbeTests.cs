using System.Runtime.Versioning;
using Tdkd.E2E.Tests.Support;
using Tdkd.TestSupport;
using Tdkd.TestSupport.Pty;
using Tdkd.TestSupport.Windows;

namespace Tdkd.E2E.Tests.Windows;

/// <summary>Another program of the same user opens the broker while it waits for an answer and holds a decrypted key.</summary>
[SupportedOSPlatform("windows")]
public sealed class ProcessProbeTests
{
    private const uint NoCrashReport = 0x2; // SEM_NOGPFAULTERRORBOX

    public ProcessProbeTests() => Requirements.StandardWindowsUser();

    [Fact]
    public async Task Neither_the_memory_nor_anything_that_leads_to_it_can_be_opened()
    {
        var processes = await ProbeAsync(PublishedBinaries.Broker);

        // The program that the user started, and the protected one that it waits for.
        Assert.Equal(2, processes.Count);
        Assert.All(processes, process =>
        {
            Assert.Empty(process.ProcessRights);
            Assert.Equal(MemoryOutcome.Refused, process.Memory);
            Assert.Equal(NoCrashReport, process.ErrorMode & NoCrashReport);
        });
        var holder = processes[^1];
        Assert.NotEqual(0, holder.Threads);
        Assert.Empty(holder.ThreadRights);
        Assert.Empty(holder.TokenRights);
    }

    /// <summary>Without this, the test above could pass because the probes do not work.</summary>
    [Fact]
    public async Task The_same_probes_take_the_key_out_of_a_broker_without_protection()
    {
        var processes = await ProbeAsync(PublishedBinaries.UnprotectedBroker);

        var holder = processes[^1];
        Assert.Equal(MemoryOutcome.Found, holder.Memory);
        Assert.Contains("read memory", holder.ProcessRights);
        Assert.Contains("write registers", holder.ThreadRights);
        Assert.Contains("change defaults", holder.TokenRights);
        Assert.Equal(0u, holder.ErrorMode & NoCrashReport);
    }

    private static async Task<IReadOnlyList<ProcessAccess>> ProbeAsync(string broker)
    {
        using var folder = new TemporaryDirectory();
        var program = folder.PathOf("tdkd-broker.exe");
        File.Copy(broker, program);
        await using var user = new BrokerSandbox(program, neverUnlocks: true);
        var key = await user.SetUpWithEndpointAsync("http://127.0.0.1:9");

        IReadOnlyList<ProcessAccess> found = [];
        await user.RunVaultCommandAsync(
            ["key", "compare", BrokerSandbox.Endpoint, "--profile", BrokerSandbox.Profile],
            PtyStep.TypeFromScreen("(not shown while you type): ", _ =>
            {
                found = [.. ProcessProbe.RunningFrom(program).Select(process => ProcessProbe.Open(process, key))];
                return "sample\n";
            }));
        return found;
    }
}
