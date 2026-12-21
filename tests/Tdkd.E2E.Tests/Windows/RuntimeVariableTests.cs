using System.Diagnostics;
using System.Runtime.Versioning;
using Tdkd.Contracts;
using Tdkd.E2E.Tests.Support;
using Tdkd.TestSupport;
using Tdkd.TestSupport.Sockets;
using Tdkd.TestSupport.Upstream;

namespace Tdkd.E2E.Tests.Windows;

/// <summary>
/// Whoever starts unlock for the user, for example with an alias, also sets its variables. The .NET runtime obeys some of them
/// before any code of a program runs. Each test first shows what its variable does to a program that does not keep it out.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class RuntimeVariableTests
{
    public RuntimeVariableTests() => Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only");

    /// <summary>
    /// When a program starts, its garbage collector reserves addresses for the heap: twice the memory of the machine and at most
    /// 256 GB, or five times its limit when it has one. Windows tells everybody how many addresses a process has, also when the
    /// process lets nobody in.
    /// </summary>
    [Fact]
    public async Task A_limit_for_the_garbage_collector_does_not_reach_the_broker()
    {
        var control = await AddressesAsync(PublishedBinaries.UnprotectedBroker);
        var broker = await AddressesAsync(PublishedBinaries.Broker);
        var measured = $"without the protection {control}; the broker {broker}";

        // The limit leaves the heap 1.25 GB instead of twice the memory of the machine, and the rest of the process stays as it
        // is. On a machine with more than a few GB of memory that takes away more than half of the addresses.
        Assert.True(control.Limited < control.Usual / 2, $"The variable does nothing at all: {measured}");
        Assert.True(Math.Abs(broker.Usual - broker.Limited) < broker.Usual / 10, $"The broker follows the variable: {measured}");
    }

    [Fact]
    public async Task The_broker_does_not_load_the_library_of_a_startup_hook()
    {
        await using var upstream = await StartAsync();
        await using var user = new BrokerSandbox();
        var (ordinary, broker) = (user.TestFile("loaded-by-ordinary-program"), user.TestFile("loaded-by-broker"));
        await DefaultHttpClient.RunAsync(
            upstream.Origin, user.FileWith(SentinelKey.Create()), StartupHook.VariablesFor(ordinary));
        Assert.True(File.Exists(ordinary), "An ordinary .NET program does not load the library");

        await user.SetUpWithEndpointAsync(upstream.Origin);
        BrokerSandbox.AssertSuccess(await user.TryUnlockAsync([], StartupHook.VariablesFor(broker)), "unlock");

        Assert.Equal(ExitCodes.Success, (await user.AskAsync()).ExitCode);
        Assert.False(File.Exists(broker), "The broker loaded the library");
    }

    /// <summary>A debugger at this port could read the memory of the process and run code in it.</summary>
    [Fact]
    public async Task The_broker_does_not_connect_to_a_debugger()
    {
        await using var ordinaryPort = new PipeServer($"tdkd-test-{Guid.NewGuid():N}");
        await using var port = new PipeServer($"tdkd-test-{Guid.NewGuid():N}");
        await using var upstream = await StartAsync();
        await using var user = new BrokerSandbox();

        // The program waits for what the debugger says, so it has to be ended.
        var ordinary = DefaultHttpClient.Start(
            upstream.Origin, user.FileWith(SentinelKey.Create()), PortVariable(ordinaryPort));
        try
        {
            await ordinaryPort.FirstBytes.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        }
        finally
        {
            ordinary.Kill();
            ordinary.Dispose();
        }

        await user.SetUpWithEndpointAsync(upstream.Origin);
        BrokerSandbox.AssertSuccess(await user.TryUnlockAsync([], PortVariable(port)), "unlock");

        Assert.Equal(ExitCodes.Success, (await user.AskAsync()).ExitCode);
        Assert.False(port.FirstBytes.IsCompleted, "The broker connected to the debugger");
    }

    private static Dictionary<string, string?> PortVariable(PipeServer port) => new() { ["DOTNET_DiagnosticPorts"] = port.Name };

    private static async Task<Addresses> AddressesAsync(string broker)
    {
        await using var upstream = await StartAsync();
        await using var user = new BrokerSandbox(broker);
        await user.SetUpWithEndpointAsync(upstream.Origin);

        var usual = await AddressesAfterUnlockAsync(user, new Dictionary<string, string?>());
        var limited = await AddressesAfterUnlockAsync(
            user, new Dictionary<string, string?> { ["DOTNET_GCHeapHardLimit"] = "10000000" }); // 256 MB, in hexadecimal
        return new Addresses(usual, limited);
    }

    private static async Task<long> AddressesAfterUnlockAsync(
        BrokerSandbox user, IReadOnlyDictionary<string, string?> variables)
    {
        BrokerSandbox.AssertSuccess(await user.TryUnlockAsync([], variables), "unlock");
        Assert.Equal(ExitCodes.Success, (await user.AskAsync()).ExitCode);
        using var daemon = Process.GetProcessById(LocalAddress.ServerProcessOf(user.Address));
        return daemon.VirtualMemorySize64;
    }

    private static async Task<FakeUpstream> StartAsync()
    {
        var upstream = await FakeUpstream.StartAsync();
        upstream.Respond = _ => SystemOne.Noul();
        return upstream;
    }

    /// <summary>The addresses of the daemon after an unlock without the variable, and after one with it.</summary>
    private readonly record struct Addresses(long Usual, long Limited)
    {
        public override string ToString() => $"{Usual >> 20} MB without the variable and {Limited >> 20} MB with it";
    }
}
