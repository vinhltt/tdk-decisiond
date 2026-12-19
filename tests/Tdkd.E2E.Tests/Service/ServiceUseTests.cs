using Tdkd.Contracts;
using Tdkd.Contracts.Protocol;
using Tdkd.E2E.Tests.Support;
using Tdkd.TestSupport;
using Tdkd.TestSupport.Upstream;

namespace Tdkd.E2E.Tests.LinuxService;

/// <summary>What the service does for the users on its list, and for everybody else.</summary>
[Collection(ServiceTests.Name)]
public class ServiceUseTests
{
    private const int CurlGotNoAnswer = 52;

    [Fact]
    public async Task A_listed_user_gets_an_answer_and_only_the_upstream_sees_the_key()
    {
        await using var upstream = await SystemOne.StartAsync();
        var (machine, key) = await ServiceMachine.StartWithEndpointAsync(upstream.Origin);
        await using var cleanup = machine;

        var answer = await machine.AskAsync();
        var status = await machine.RunAsAgentAsync(ServiceMachine.Client, "status");
        var service = await machine.RunAsAgentAsync(ServiceMachine.Broker, "service", "status");

        Assert.True(answer.ExitCode == ExitCodes.Success, answer.StandardError);
        Assert.Contains("protection: L2", status.StandardOutput);
        Assert.Matches(@"Running:\s+yes", service.StandardOutput);
        Assert.Matches($@"Users:\s+{machine.Agent}\n", service.StandardOutput);
        Assert.Equal(key.Value, Assert.Single(upstream.Requests).Headers["x-api-key"]);
        Assert.False(key.IsIn(machine.Printed), "A command showed the key");
    }

    [Fact]
    public async Task The_restrictions_of_the_unit_leave_room_for_a_request_over_TLS()
    {
        using var authority = new TestCertificateAuthority();
        await using var upstream = await FakeUpstream.StartAsync(authority.IssueServerCertificate());
        upstream.Respond = _ => SystemOne.Noul();
        var origin = new UriBuilder(upstream.Origin) { Host = "localhost" }.Uri.GetLeftPart(UriPartial.Authority);
        var (machine, key) = await ServiceMachine.StartWithEndpointAsync(origin, authority.CertificatePem);
        await using var cleanup = machine;
        var process = await machine.ProcessIdAsync();

        var answer = await machine.AskAsync();

        Assert.True(answer.ExitCode == ExitCodes.Success, answer.StandardError + await machine.JournalAsync());
        Assert.Equal(key.Value, Assert.Single(upstream.Requests).Headers["x-api-key"]);
        Assert.Equal(process, await machine.ProcessIdAsync());
    }

    [Fact]
    public async Task Somebody_who_is_not_on_the_list_is_cut_off()
    {
        await using var upstream = await SystemOne.StartAsync();
        var (machine, _) = await ServiceMachine.StartWithEndpointAsync(upstream.Origin);
        await using var cleanup = machine;

        // The kernel stops a user at the socket. Root passes every permission, so only the service itself can refuse it.
        var stranger = await machine.RunAsStrangerAsync(ServiceMachine.Client, "status");
        var root = await machine.RunAsRootAsync(CurlCommand("GET", BrokerProtocol.StatusPath));
        var agent = await machine.RunAsAgentAsync(CurlCommand("GET", BrokerProtocol.StatusPath));

        Assert.Contains("may not use the socket", stranger.StandardOutput);
        Assert.DoesNotContain(ServiceMachine.Profile, stranger.StandardOutput);
        Assert.Equal((CurlGotNoAnswer, ""), (root.ExitCode, root.StandardOutput));
        Assert.Equal(0, agent.ExitCode);
        Assert.Contains(ServiceMachine.Profile, agent.StandardOutput);
    }

    [Fact]
    public async Task A_listed_user_cannot_stop_the_service()
    {
        await using var upstream = await SystemOne.StartAsync();
        var (machine, _) = await ServiceMachine.StartWithEndpointAsync(upstream.Origin);
        await using var cleanup = machine;
        var process = await machine.ProcessIdAsync();

        var locked = await machine.RunAsAgentAsync([.. CurlCommand("POST", BrokerProtocol.LockPath), "--include"]);
        var killed = await machine.RunAsAgentAsync("kill", $"{process}");
        var stopped = await machine.RunAsAgentAsync("systemctl", "--no-ask-password", "stop", ServiceMachine.Unit);

        Assert.Contains(BrokerErrorCodes.LockNotAllowed, locked.StandardOutput);
        Assert.NotEqual(0, killed.ExitCode);
        Assert.NotEqual(0, stopped.ExitCode);
        Assert.Equal(process, await machine.ProcessIdAsync());
        Assert.Equal(ExitCodes.Success, (await machine.AskAsync()).ExitCode);
    }

    [Fact]
    public async Task The_used_budget_survives_a_restart_and_a_crash()
    {
        await using var upstream = await SystemOne.StartAsync();
        var (machine, _) = await ServiceMachine.StartWithEndpointAsync(upstream.Origin);
        await using var cleanup = machine;
        await machine.RequireBrokerAsync(
        [
            "budget", "set", "--profile", ServiceMachine.Profile, "--provider", ServiceMachine.Endpoint, "--requests-per-day", "3",
            "--service",
        ]);

        Assert.Equal(ExitCodes.Success, (await machine.AskAsync()).ExitCode);
        await machine.RequireRootAsync("systemctl", "restart", ServiceMachine.Unit);
        Assert.Equal(ExitCodes.Success, (await machine.AskAsync()).ExitCode);
        Assert.Equal(ExitCodes.Success, (await machine.AskAsync()).ExitCode);

        var process = await machine.ProcessIdAsync();
        await machine.RequireRootAsync("kill", "-KILL", $"{process}");
        await machine.WaitUntilAsync(
            async () => await machine.ProcessIdAsync() is not 0 and var next && next != process
                && await machine.ExistsAsync(ServiceMachine.Socket),
            "The restart by systemd");

        Assert.Equal(ExitCodes.BudgetExhausted, (await machine.AskAsync()).ExitCode);
        Assert.Equal(3, upstream.Requests.Count);
    }

    [Fact]
    public async Task With_a_damaged_budget_file_the_service_serves_nobody()
    {
        await using var upstream = await SystemOne.StartAsync();
        var (machine, _) = await ServiceMachine.StartWithEndpointAsync(upstream.Origin);
        await using var cleanup = machine;
        const string budget = $"{ServiceMachine.Data}/budget.json";

        await machine.RequireRootAsync("truncate", "--size=5", budget);
        var restart = await machine.RunAsRootAsync("systemctl", "restart", ServiceMachine.Unit);
        var refused = await machine.AskAsync();
        var status = await machine.RunAsAgentAsync(ServiceMachine.Broker, "service", "status");
        var journal = await machine.JournalAsync();
        await machine.RequireRootAsync("rm", budget);
        await machine.RequireBrokerAsync(["service", "install"]);

        Assert.NotEqual(0, restart.ExitCode);
        Assert.Equal(ExitCodes.BrokerLocked, refused.ExitCode);
        Assert.Matches(@"Running:\s+no, it failed", status.StandardOutput);
        Assert.Contains($"{budget} is damaged", journal);
        Assert.Equal(ExitCodes.Success, (await machine.AskAsync()).ExitCode);
    }

    private static string[] CurlCommand(string method, string path) =>
    [
        "curl", "--silent", "--show-error", "--max-time", "10", "--unix-socket", ServiceMachine.Socket, "--request", method,
        "--header", $"{BrokerProtocol.VersionHeader}: {BrokerProtocol.Version}", $"http://tdkd-broker{path}",
    ];
}
