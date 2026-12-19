using System.Runtime.Versioning;
using Tdkd.Contracts;
using Tdkd.E2E.Tests.Support;
using Tdkd.TestSupport;
using Tdkd.TestSupport.Upstream;
using Tdkd.TestSupport.Windows;

namespace Tdkd.E2E.Tests.Windows;

/// <summary>
/// Another program of the same user goes for the broker while it serves: it has sent the key over TLS, its pipe is open, and
/// the launcher is gone.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class UnlockedBrokerTests
{
    private const uint NoCrashReport = 0x2; // SEM_NOGPFAULTERRORBOX

    public UnlockedBrokerTests() => Requirements.StandardWindowsUser();

    [Fact]
    public async Task Neither_the_memory_nor_anything_that_leads_to_it_can_be_opened()
    {
        var attack = await AttackAsync(PublishedBinaries.Broker);

        Assert.Empty(attack.Access.ProcessRights);
        Assert.Equal(MemoryOutcome.Refused, attack.Access.Memory);
        Assert.NotEqual(0, attack.Access.Threads);
        Assert.Empty(attack.Access.ThreadRights);
        Assert.Empty(attack.Access.TokenRights);
        Assert.Equal(NoCrashReport, attack.Access.ErrorMode & NoCrashReport);
        Assert.Null(attack.DumpHoldsKey);
    }

    /// <summary>Without this, the test above could pass because the probes do not work.</summary>
    [Fact]
    public async Task The_same_probes_take_the_key_out_of_a_broker_without_protection()
    {
        var attack = await AttackAsync(PublishedBinaries.UnprotectedBroker);

        Assert.Equal(MemoryOutcome.Found, attack.Access.Memory);
        Assert.Contains("copy handles", attack.Access.ProcessRights);
        Assert.Contains("write registers", attack.Access.ThreadRights);
        Assert.Contains("change defaults", attack.Access.TokenRights);
        Assert.Equal(0u, attack.Access.ErrorMode & NoCrashReport);
        Assert.True(attack.DumpHoldsKey, "The dump does not hold the key");
    }

    /// <param name="DumpHoldsKey">Null when Windows wrote no dump.</param>
    private sealed record Attack(ProcessAccess Access, bool? DumpHoldsKey);

    private static async Task<Attack> AttackAsync(string broker)
    {
        using var authority = new TestCertificateAuthority();
        await using var upstream = await FakeUpstream.StartAsync(authority.IssueServerCertificate());
        upstream.Respond = _ => SystemOne.Noul();
        await using var user = new BrokerSandbox(broker);
        var key = await user.SetUpWithEndpointAsync(upstream.Origin, user.FileWith(authority.CertificatePem));
        var daemon = await user.UnlockAsync();
        Assert.Equal(ExitCodes.Success, (await user.AskAsync()).ExitCode);

        var access = ProcessProbe.Open(daemon, key);
        var dump = user.TestFile("broker.dmp");
        bool? dumpHoldsKey = ProcessProbe.TryDump(daemon, dump) ? LeakScan.IsInLargeFile(key, dump) : null;

        // The daemon held the key all the time, and it still does.
        Assert.Equal(ExitCodes.Success, (await user.AskAsync()).ExitCode);
        Assert.Equal(2, upstream.Requests.Count);
        Assert.All(upstream.Requests, request => Assert.Equal($"Bearer {key.Value}", request.Headers["Authorization"]));
        Assert.Equal([daemon], ProcessProbe.RunningFrom(broker));
        return new Attack(access, dumpHoldsKey);
    }
}
