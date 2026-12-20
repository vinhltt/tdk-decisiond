using Tdkd.Contracts;
using Tdkd.Contracts.Protocol;
using Tdkd.E2E.Tests.Support;
using Tdkd.TestSupport;
using Tdkd.TestSupport.Upstream;

namespace Tdkd.E2E.Tests.Service;

/// <summary>What the service does for the users on its list, and for everybody else.</summary>
[Collection(ServiceTests.Name)]
public class ServiceUseTests
{
    /// <summary>An empty answer, or a connection that broke while curl sent its request or waited.</summary>
    private static readonly int[] CurlGotNoAnswer = [52, 55, 56];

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
    public async Task The_restrictions_of_the_service_leave_room_for_a_request_over_TLS()
    {
        using var authority = new TestCertificateAuthority();
        await using var upstream = await FakeUpstream.StartAsync(authority.IssueServerCertificate());
        upstream.Respond = _ => SystemOne.Noul();
        var origin = new UriBuilder(upstream.Origin) { Host = "localhost" }.Uri.GetLeftPart(UriPartial.Authority);
        var (machine, key) = await ServiceMachine.StartWithEndpointAsync(origin, authority.CertificatePem);
        await using var cleanup = machine;
        var process = await machine.ProcessIdAsync();

        var answer = await machine.AskAsync();

        Assert.True(answer.ExitCode == ExitCodes.Success, answer.StandardError + await machine.LogAsync());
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
        Assert.Contains(root.ExitCode, CurlGotNoAnswer);
        Assert.Equal("", root.StandardOutput);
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
        var stopped = await machine.RunAsAgentAsync(ServiceMachine.Host.StopCommand);

        Assert.Contains(BrokerErrorCodes.LockNotAllowed, locked.StandardOutput);
        Assert.NotEqual(0, killed.ExitCode);
        Assert.NotEqual(0, stopped.ExitCode);
        Assert.Equal(process, await machine.ProcessIdAsync());
        Assert.Equal(ExitCodes.Success, (await machine.AskAsync()).ExitCode);
    }

    [Fact]
    public async Task While_the_service_is_stopped_the_client_says_so_and_nobody_takes_its_address()
    {
        await using var upstream = await SystemOne.StartAsync();
        var (machine, _) = await ServiceMachine.StartWithEndpointAsync(upstream.Origin);
        await using var cleanup = machine;
        await machine.RequireRootAsync(ServiceMachine.Host.StopCommand);
        await machine.WaitUntilAsync(async () => await machine.ProcessIdAsync() == 0, "The end of the process");

        await machine.RequireClientNamesTheWayBackAsync();
        await machine.RequireAddressIsClosedAsync();
    }

    [Fact]
    public async Task The_used_budget_survives_a_restart_and_a_crash()
    {
        await using var upstream = await SystemOne.StartAsync();
        var (machine, _) = await ServiceMachine.StartWithEndpointAsync(upstream.Origin);
        await using var cleanup = machine;
        await machine.SetBudgetAsync("--requests-per-day", 3);

        Assert.Equal(ExitCodes.Success, (await machine.AskAsync()).ExitCode);
        Assert.True(await ServiceMachine.Host.RestartAsync(machine));
        Assert.Equal(ExitCodes.Success, (await machine.AskAsync()).ExitCode);
        Assert.Equal(ExitCodes.Success, (await machine.AskAsync()).ExitCode);

        var process = await machine.ProcessIdAsync();
        await machine.RequireRootAsync("kill", "-KILL", $"{process}");
        await machine.WaitUntilAsync(
            async () => await machine.ProcessIdAsync() is not 0 and var next && next != process
                && await machine.ExistsAsync(ServiceMachine.Socket),
            "The restart after a crash");

        Assert.Equal(ExitCodes.BudgetExhausted, (await machine.AskAsync()).ExitCode);
        Assert.Equal(3, upstream.Requests.Count);
    }

    /// <summary>It opens every profile of its vault by itself, so there is nothing that the user could unlock.</summary>
    [Fact]
    public async Task The_agent_is_told_what_an_administrator_changes_in_the_service()
    {
        await using var upstream = await SystemOne.StartAsync();
        var (machine, _) = await ServiceMachine.StartWithEndpointAsync(upstream.Origin);
        await using var cleanup = machine;
        await machine.SetBudgetAsync("--requests-per-day", 0);

        var overBudget = await machine.AskAsync();
        var unknownProfile = await machine.RunAsAgentAsync(
            ServiceMachine.Client, "is", "--question", "Is this a sample?", "--profile", "sample-other");

        Assert.Equal(
            (ExitCodes.BudgetExhausted, ExitCodes.ProfileNotUnlocked), (overBudget.ExitCode, unknownProfile.ExitCode));
        Assert.Contains(
            ServiceMachine.Host.AdministratorCommand(
                $"budget set --profile {ServiceMachine.Profile} --provider {ServiceMachine.Endpoint} --service"),
            overBudget.StandardError);
        Assert.Contains(
            ServiceMachine.Host.AdministratorCommand("provision --profile sample-other --provider"), unknownProfile.StandardError);
        Assert.DoesNotContain("unlock", overBudget.StandardError + unknownProfile.StandardError);

        await machine.SetBudgetAsync("--requests-per-day", 1);
        Assert.Equal(ExitCodes.Success, (await machine.AskAsync()).ExitCode);
    }

    /// <summary>The request was sent, so it stays in the used budget, with the tokens that it probably cost.</summary>
    [Theory]
    [InlineData("--requests-per-day")]
    [InlineData("--input-tokens-per-day")]
    public async Task A_request_that_an_interruption_cuts_off_is_not_given_back(string limit)
    {
        await using var upstream = await SystemOne.StartAsync();
        upstream.Respond = _ => SystemOne.Noul() with
        {
            Delay = upstream.Requests.Count == 1 ? TimeSpan.FromMinutes(2) : TimeSpan.Zero,
        };
        var (machine, _) = await ServiceMachine.StartWithEndpointAsync(upstream.Origin);
        await using var cleanup = machine;
        await machine.SetBudgetAsync(limit, 1);
        var process = await machine.ProcessIdAsync();

        var cutOff = machine.AskAsync();
        await machine.WaitUntilAsync(() => Task.FromResult(upstream.Requests.Count == 1), "The request to the upstream");
        var interrupted = await ServiceMachine.Host.InterruptAsync(machine);
        await machine.WaitUntilAsync(
            async () => await machine.ProcessIdAsync() is not 0 and var next && next != process
                && await machine.ExistsAsync(ServiceMachine.Socket),
            "The start after the interruption");

        Assert.True(interrupted.ExitCode == 0, interrupted.StandardError);
        Assert.NotEqual(ExitCodes.Success, (await cutOff).ExitCode);
        Assert.Equal(ExitCodes.BudgetExhausted, (await machine.AskAsync()).ExitCode);
        Assert.Single(upstream.Requests);
    }

    [Fact]
    public async Task With_a_damaged_budget_file_the_service_serves_nobody()
    {
        await using var upstream = await SystemOne.StartAsync();
        var (machine, _) = await ServiceMachine.StartWithEndpointAsync(upstream.Origin);
        await using var cleanup = machine;
        var budget = $"{ServiceMachine.Host.Data}/budget.json";

        await machine.RequireRootAsync("sh", "-c", $"printf '{{\"' > '{budget}'");
        var restarted = await ServiceMachine.Host.RestartAsync(machine);
        var refused = await machine.AskAsync();
        var status = await machine.RunAsAgentAsync(ServiceMachine.Broker, "service", "status");
        var log = await machine.LogAsync();
        await machine.RequireRootAsync("rm", budget);
        await machine.RequireBrokerAsync(["service", "install"]);

        Assert.False(restarted);
        Assert.Equal(ExitCodes.BrokerLocked, refused.ExitCode);
        Assert.Matches(@"Running:\s+no, it failed", status.StandardOutput);
        Assert.Contains($"{budget} is damaged", log);
        Assert.Equal(ExitCodes.Success, (await machine.AskAsync()).ExitCode);
    }

    private static string[] CurlCommand(string method, string path) =>
    [
        "curl", "--silent", "--show-error", "--max-time", "10", "--unix-socket", ServiceMachine.Socket, "--request", method,
        "--header", $"{BrokerProtocol.VersionHeader}: {BrokerProtocol.Version}", $"http://tdkd-broker{path}",
    ];
}
