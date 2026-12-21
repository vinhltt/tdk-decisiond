using System.Runtime.Versioning;
using Tdkd.Contracts;
using Tdkd.Contracts.Protocol;
using Tdkd.E2E.Tests.Support;
using Tdkd.TestSupport;
using Tdkd.TestSupport.Upstream;

namespace Tdkd.E2E.Tests.WindowsService;

/// <summary>What the service does for the users on its list, and for everybody else.</summary>
[Collection(ServiceTests.Name)]
[SupportedOSPlatform("windows")]
public sealed class ServiceUseTests
{
    [Fact]
    public async Task A_listed_user_gets_an_answer_and_only_the_upstream_sees_the_key()
    {
        using var authority = new TestCertificateAuthority();
        await using var upstream = await FakeUpstream.StartAsync(authority.IssueServerCertificate());
        upstream.Respond = _ => SystemOne.Noul();
        var (machine, key) = await ServiceMachine.StartWithEndpointAsync(upstream.Origin, authority.CertificatePem);
        await using var cleanup = machine;

        await machine.RequireAnswerAsync();
        var service = await machine.RunAsAgentAsync(ServiceMachine.Broker, "service", "status");

        Assert.Equal(key.Value, Assert.Single(upstream.Requests).Headers["x-api-key"]);
        Assert.Matches(@"Running:\s+yes", service.StandardOutput);
        Assert.Matches(@"Starts with system:\s+yes", service.StandardOutput);
        Assert.Contains("encrypted with a key of this machine", service.StandardOutput);
        Assert.Contains($@"\{machine.Agent.Name}", service.StandardOutput);
        Assert.False(key.IsIn(machine.Printed), "A command showed the key");
    }

    /// <summary>The same service is a boundary for one of the two users and only an obstacle for the other.</summary>
    [Fact]
    public async Task The_status_says_what_the_service_is_worth_for_the_account()
    {
        await using var upstream = await SystemOne.StartAsync();
        var (machine, _) = await ServiceMachine.StartWithEndpointAsync(upstream.Origin);
        await using var cleanup = machine;

        var agent = await machine.RunAsAgentAsync(ServiceMachine.Client, "status");
        var administrator = await machine.RunAsAsync(machine.Administrator, "", ServiceMachine.Client, "status");

        Assert.All([agent, administrator], status => Assert.Contains("protection: L2", status.StandardOutput));
        Assert.Contains("account: standard", agent.StandardOutput);
        Assert.DoesNotContain("this account is an administrator", agent.StandardOutput);
        Assert.Contains("account: administrator", administrator.StandardOutput);
        Assert.Contains(
            "this account is an administrator, so L2 only makes access to the keys harder", administrator.StandardOutput);
    }

    [Fact]
    public async Task Somebody_who_is_not_on_the_list_is_refused()
    {
        await using var upstream = await SystemOne.StartAsync();
        var (machine, _) = await ServiceMachine.StartWithEndpointAsync(upstream.Origin);
        await using var cleanup = machine;
        string[] install = ["service", "install", "--user", machine.Agent.Name];
        await machine.RequireBrokerAsync([.. install, "--user", machine.Administrator.Name, "--user", Environment.UserName]);
        var listed = await machine.RunAsAsync(machine.Administrator, "", ServiceMachine.Client, "status");
        var listedStranger = await ServiceMachine.RunAsync(ServiceMachine.Client, "status");

        await machine.RequireBrokerAsync(install);
        var removed = await machine.RunAsAsync(machine.Administrator, "", ServiceMachine.Client, "status");
        var stranger = await ServiceMachine.RunAsync(ServiceMachine.Client, "status");

        Assert.All([listed, listedStranger], status => Assert.Contains(ServiceMachine.Profile, status.StandardOutput));
        Assert.All([removed, stranger], status =>
        {
            Assert.Contains("this user may not use the pipe", status.StandardOutput + status.StandardError);
            Assert.DoesNotContain(ServiceMachine.Profile, status.StandardOutput);
        });
        await machine.RequireAnswerAsync();
    }

    [Fact]
    public async Task A_listed_user_cannot_stop_the_service_through_its_pipe()
    {
        await using var upstream = await SystemOne.StartAsync();
        var (machine, _) = await ServiceMachine.StartWithEndpointAsync(upstream.Origin);
        await using var cleanup = machine;
        var process = await ServiceMachine.ProcessIdAsync();

        var status = await SendAsync(machine, "GET", BrokerProtocol.StatusPath);
        var locked = await SendAsync(machine, "POST", BrokerProtocol.LockPath);

        Assert.StartsWith("200", status.StandardOutput);
        Assert.Contains(BrokerErrorCodes.LockNotAllowed, locked.StandardOutput);
        Assert.Equal(process, await ServiceMachine.ProcessIdAsync());
        await machine.RequireAnswerAsync();
    }

    /// <summary>
    /// A user who may talk to the service may not answer in its place. The pipe still shows the service as its owner then, so
    /// no other user could tell.
    /// </summary>
    [Fact]
    public async Task A_listed_user_cannot_join_the_pipe_but_can_take_its_name_while_the_service_is_stopped()
    {
        await using var upstream = await SystemOne.StartAsync();
        var (machine, _) = await ServiceMachine.StartWithEndpointAsync(upstream.Origin);
        await using var cleanup = machine;
        var record = machine.SharedFile("record");

        var refused = await machine.RunHelperAsync(machine.Agent, "", "listen", ServiceMachine.Pipe, record);
        Assert.NotEqual(0, refused.ExitCode);
        Assert.DoesNotContain("listening", refused.StandardOutput);
        await machine.RequireAnswerAsync();

        await ServiceMachine.RequireAsync("net.exe", "stop", ServiceMachine.Service);
        ProcessResult start;
        ProcessResult asked;
        await using (await machine.TakePipeAsync(machine.Agent, record))
        {
            start = await ServiceMachine.RunAsync("net.exe", "start", ServiceMachine.Service);
            asked = await machine.AskAsync();
        }

        Assert.NotEqual(0, start.ExitCode);
        Assert.Contains($"Another program already serves the pipe {ServiceMachine.Pipe}", await ServiceMachine.MessagesAsync());
        Assert.Equal(ExitCodes.BrokerLocked, asked.ExitCode);
        Assert.Contains("is not served by the service", asked.StandardError);
        Assert.Matches(@"\Aconnections=[1-9]\d*\n\z", File.ReadAllText(record)); // The client came and sent nothing.

        // Windows starts the service again some seconds after a failure, and nobody has to do anything.
        await machine.WaitUntilAsync(async () => await ServiceMachine.StateAsync() == "RUNNING", "The restart by Windows");
        await machine.RequireAnswerAsync();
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

        await machine.RequireAnswerAsync();
        await ServiceMachine.RequireAsync("net.exe", "stop", ServiceMachine.Service);
        await ServiceMachine.RequireAsync("net.exe", "start", ServiceMachine.Service);
        await machine.RequireAnswerAsync();
        await machine.RequireAnswerAsync();

        var process = await ServiceMachine.ProcessIdAsync();
        await ServiceMachine.RequireAsync("taskkill.exe", "/f", "/pid", $"{process}");
        await machine.WaitUntilAsync(
            async () => await ServiceMachine.ProcessIdAsync() is not 0 and var next && next != process
                && await ServiceMachine.StateAsync() == "RUNNING",
            "The restart by Windows");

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
        string[] budget =
            ["budget", "set", "--profile", ServiceMachine.Profile, "--provider", ServiceMachine.Endpoint, "--service"];
        await machine.RequireBrokerAsync([.. budget, "--requests-per-day", "0"]);

        var overBudget = await machine.AskAsync();
        var unknownProfile = await machine.RunAsAgentAsync(
            ServiceMachine.Client, "is", "--question", "Is this a sample?", "--profile", "sample-other");

        Assert.Equal(
            (ExitCodes.BudgetExhausted, ExitCodes.ProfileNotUnlocked), (overBudget.ExitCode, unknownProfile.ExitCode));
        Assert.Contains($"& \"{ServiceMachine.Broker}\" {string.Join(' ', budget)}", overBudget.StandardError);
        Assert.Contains(
            $"& \"{ServiceMachine.Broker}\" provision --profile sample-other --provider", unknownProfile.StandardError);
        Assert.DoesNotContain("unlock", overBudget.StandardError + unknownProfile.StandardError);

        await machine.RequireBrokerAsync([.. budget, "--requests-per-day", "1"]);
        await machine.RequireAnswerAsync();
    }

    /// <summary>Windows asks the service to stop, which then wipes its keys, ends its requests and says that it was no failure.</summary>
    [Fact]
    public async Task The_service_stops_in_order()
    {
        await using var upstream = await SystemOne.StartAsync();
        var (machine, _) = await ServiceMachine.StartWithEndpointAsync(upstream.Origin);
        await using var cleanup = machine;

        await ServiceMachine.RequireAsync("net.exe", "stop", ServiceMachine.Service);
        var state = await ServiceMachine.RequireAsync("sc.exe", "query", ServiceMachine.Service);
        var log = await File.ReadAllLinesAsync(
            Path.Combine(ServiceMachine.Data, "audit.log"), TestContext.Current.CancellationToken);
        var status = await machine.RunAsAgentAsync(ServiceMachine.Broker, "service", "status");

        Assert.Matches(@"STATE\s+: 1\s+STOPPED", state);
        Assert.Matches(@"WIN32_EXIT_CODE\s+: 0\s", state);
        Assert.Contains("stopped", log[^1]);
        Assert.Matches(@"Running:\s+no\r?\n", status.StandardOutput);
        Assert.Contains("Restart-Service tdkd-broker", status.StandardOutput);
    }

    [Fact]
    public async Task With_a_damaged_budget_file_the_service_serves_nobody_and_says_why()
    {
        await using var upstream = await SystemOne.StartAsync();
        var (machine, _) = await ServiceMachine.StartWithEndpointAsync(upstream.Origin);
        await using var cleanup = machine;
        var budget = Path.Combine(ServiceMachine.Data, "budget.json");

        await ServiceMachine.RequireAsync("net.exe", "stop", ServiceMachine.Service);
        await File.WriteAllTextAsync(budget, "{\"sam", TestContext.Current.CancellationToken);
        var failed = await machine.RunBrokerAsync(["service", "install"]);
        var refused = await machine.AskAsync();
        var status = await machine.RunAsAgentAsync(ServiceMachine.Broker, "service", "status");
        var messages = await ServiceMachine.MessagesAsync();
        File.Delete(budget);
        await machine.RequireBrokerAsync(["service", "install"]);

        Assert.Equal(ExitCodes.InternalError, failed.ExitCode);
        Assert.Contains("did not start", failed.Screen);
        Assert.Contains("wevtutil qe Application", failed.Screen);
        Assert.Equal(ExitCodes.BrokerLocked, refused.ExitCode);
        Assert.Matches(@"Running:\s+no, it failed", status.StandardOutput);
        Assert.Contains($"{budget} is damaged", messages);
        await machine.RequireAnswerAsync();
    }

    private static Task<ProcessResult> SendAsync(ServiceMachine machine, string method, string path) => machine.RunHelperAsync(
        machine.Agent, "", "send-request", ServiceMachine.Pipe, method, path, BrokerProtocol.VersionHeader, BrokerProtocol.Version);
}
