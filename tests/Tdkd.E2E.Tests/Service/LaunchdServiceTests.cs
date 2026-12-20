using System.Globalization;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using Tdkd.Contracts;
using Tdkd.E2E.Tests.Install;
using Tdkd.E2E.Tests.MacOS;
using Tdkd.E2E.Tests.Support;
using Tdkd.TestSupport;

namespace Tdkd.E2E.Tests.Service;

/// <summary>What protects the service on macOS alone. Root makes the same attempt each time, like in the other tests.</summary>
[Collection(ServiceTests.Name)]
[Trait("OnlyOn", "macOS")]
[SupportedOSPlatform("macos")]
public class LaunchdServiceTests
{
    private const uint AdministratorsGroup = 80;
    private const string ProgramsParent = "/opt/tdkd";
    private const string PathFile = "/etc/paths.d/tdkd";

    public LaunchdServiceTests() => MacRequirements.System();

    private static ServiceHost Host => ServiceMachine.Host;

    [Fact]
    public async Task The_agent_cannot_read_the_memory_but_root_finds_the_key_there()
    {
        await using var upstream = await SystemOne.StartAsync();
        var (machine, key) = await ServiceMachine.StartWithEndpointAsync(upstream.Origin);
        await using var cleanup = machine;
        Assert.Equal(ExitCodes.Success, (await machine.AskAsync()).ExitCode);
        await MacRequirements.DebuggingAsync();
        var folder = machine.SharedFolder();
        var reader = $"{folder}/memory-reader";
        await MemoryReader.BuildAsync(reader);
        var wanted = $"{folder}/wanted";
        await File.WriteAllTextAsync(wanted, key.Value, TestContext.Current.CancellationToken);
        string[] command = [reader, $"{await machine.ProcessIdAsync()}", wanted];

        var agent = await machine.RunAsAgentAsync(command);
        var root = await machine.RunAsRootAsync(command);

        Assert.Equal((MemoryReader.Refused, ""), (agent.ExitCode, agent.StandardOutput));
        Assert.True(root.ExitCode == 0, root.StandardError);
        Assert.Contains(root.StandardOutput.Trim().Split(' '), count => count != "0");
    }

    [Fact]
    public async Task The_variables_of_the_process_are_closed_to_the_agent()
    {
        await using var upstream = await SystemOne.StartAsync();
        var (machine, _) = await ServiceMachine.StartWithEndpointAsync(upstream.Origin);
        await using var cleanup = machine;
        const string variable = "XPC_SERVICE_NAME=tdkd-broker"; // launchd sets it
        string[] command = ["ps", "-E", "-ww", "-o", "command=", "-p", $"{await machine.ProcessIdAsync()}"];

        var agent = await machine.RunAsAgentAsync(command);
        var root = await machine.RunAsRootAsync(command);

        Assert.Contains("tdkd-broker", agent.StandardOutput);
        Assert.DoesNotContain(variable, agent.StandardOutput);
        Assert.Contains(variable, root.StandardOutput);
    }

    [Fact]
    public async Task The_process_runs_under_its_own_account_without_the_rights_of_an_administrator()
    {
        await using var upstream = await SystemOne.StartAsync();
        var (machine, _) = await ServiceMachine.StartWithEndpointAsync(upstream.Origin);
        await using var cleanup = machine;
        var process = await machine.ProcessIdAsync();

        var account = (await machine.RequireRootAsync("id", "-u", ServiceHost.Account)).Trim();
        var shown = await machine.RequireRootAsync("ps", "-o", "uid=", "-o", "ruid=", "-o", "svuid=", "-p", $"{process}");
        var groups = await Host.GroupsOfAsync(machine, process);
        var login = await machine.RequireRootAsync("dscl", ".", "-read", $"/Users/{ServiceHost.Account}", "UserShell", "NFSHomeDirectory");
        var users = await machine.RequireRootAsync("dscl", ".", "-list", "/Users", "UniqueID");

        Assert.Equal([account, account, account], shown.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(id => id.Trim()));
        Assert.InRange(int.Parse(account, CultureInfo.InvariantCulture), 450, 499);
        Assert.DoesNotContain(0u, groups);
        Assert.DoesNotContain(AdministratorsGroup, groups);
        Assert.Contains("/usr/bin/false", login);
        Assert.Contains("/var/empty", login);
        Assert.Single(users.Split('\n'), line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() == account);
        Assert.Contains(
            "in a file that only the service can read",
            (await machine.RunAsAgentAsync(ServiceMachine.Broker, "service", "status")).StandardOutput);
    }

    [Fact]
    public async Task The_agent_cannot_stop_or_change_the_job_of_the_service()
    {
        await using var upstream = await SystemOne.StartAsync();
        var (machine, _) = await ServiceMachine.StartWithEndpointAsync(upstream.Origin);
        await using var cleanup = machine;
        var process = await machine.ProcessIdAsync();

        string[][] attempts =
        [
            ["launchctl", "kill", "SIGTERM", "system/tdkd-broker"],
            ["launchctl", "disable", "system/tdkd-broker"],
            ["launchctl", "unload", "-w", Host.ServiceFile],
            ["launchctl", "debug", "system/tdkd-broker", "--program", "/usr/bin/false"],
        ];
        foreach (var attempt in attempts)
        {
            var result = await machine.RunAsAgentAsync(attempt);

            // Some of these report success although launchd refused, so only the process counts.
            var now = await machine.ProcessIdAsync();
            Assert.True(
                now == process,
                $"{string.Join(' ', attempt)}: exit code {result.ExitCode}, {result.StandardError}. Process {process} became {now}");
        }

        // Nothing of it waits for the next start of the job either.
        Assert.True(await Host.RestartAsync(machine));
        Assert.Equal(ExitCodes.Success, (await machine.AskAsync()).ExitCode);
    }

    /// <summary>
    /// The limit of the service on macOS, written down as a test: launchd lets every user start a job of the system again, and
    /// also hold it before its first step. That interrupts the service, but it gives nothing away and no budget back.
    /// </summary>
    [Fact]
    public async Task The_agent_can_interrupt_the_service_but_gains_nothing_by_it()
    {
        await using var upstream = await SystemOne.StartAsync();
        var (machine, _) = await ServiceMachine.StartWithEndpointAsync(upstream.Origin);
        await using var cleanup = machine;
        await machine.RequireBrokerAsync(
        [
            "budget", "set", "--profile", ServiceMachine.Profile, "--provider", ServiceMachine.Endpoint, "--requests-per-day", "2",
            "--service",
        ]);
        Assert.Equal(ExitCodes.Success, (await machine.AskAsync()).ExitCode);
        var process = await machine.ProcessIdAsync();

        var restarted = await machine.RunAsAgentAsync("launchctl", "kickstart", "-k", "system/tdkd-broker");
        await machine.WaitUntilAsync(
            async () => await machine.ProcessIdAsync() is not 0 and var next && next != process, "The start after the interruption");
        Assert.Equal(ExitCodes.Success, (await machine.AskAsync()).ExitCode);
        var held = await machine.RunAsAgentAsync("launchctl", "kickstart", "-k", "-s", "system/tdkd-broker");
        var withoutService = await machine.AskAsync();
        await machine.RequireBrokerAsync(["service", "install"]);

        Assert.True(
            (restarted.ExitCode, held.ExitCode, withoutService.ExitCode) == (0, 0, ExitCodes.BrokerLocked),
            "launchd keeps the agent from this now. Correct what the documentation says about it");
        Assert.Equal(ExitCodes.BudgetExhausted, (await machine.AskAsync()).ExitCode);
        Assert.Equal(2, upstream.Requests.Count);
    }

    /// <summary>With the commands of the documentation first, and then with the one that the status names.</summary>
    [Fact]
    public async Task Root_stops_the_service_and_starts_it_again()
    {
        await using var upstream = await SystemOne.StartAsync();
        var (machine, _) = await ServiceMachine.StartWithEndpointAsync(upstream.Origin);
        await using var cleanup = machine;

        await machine.RequireRootAsync(Host.StopCommand);
        await machine.WaitUntilAsync(async () => await machine.ProcessIdAsync() == 0, "The end of the process");
        var stopped = await machine.RunAsAgentAsync(ServiceMachine.Broker, "service", "status");
        var refused = await machine.AskAsync();
        await machine.RequireRootAsync("launchctl", "bootstrap", "system", Host.ServiceFile);
        await machine.WaitUntilAsync(async () => await machine.ProcessIdAsync() != 0, "The start of the job");

        Assert.Matches(@"Running:\s+no\n", stopped.StandardOutput);
        Assert.Matches(@"Starts with system:\s+yes\n", stopped.StandardOutput);
        Assert.Contains(Host.AdministratorCommand("service install"), stopped.StandardOutput);
        Assert.Equal(ExitCodes.BrokerLocked, refused.ExitCode);
        Assert.Equal(ExitCodes.Success, (await machine.AskAsync()).ExitCode);

        await machine.RequireRootAsync("launchctl", "disable", "system/tdkd-broker");
        await machine.RequireRootAsync(Host.StopCommand);
        var switchedOff = await machine.RunAsAgentAsync(ServiceMachine.Broker, "service", "status");
        await machine.RequireBrokerAsync(["service", "install"]);
        var running = await machine.RunAsAgentAsync(ServiceMachine.Broker, "service", "status");

        Assert.Matches(@"Starts with system:\s+no\n", switchedOff.StandardOutput);
        Assert.Matches(@"Running:\s+yes\n", running.StandardOutput);
        Assert.Matches(@"Starts with system:\s+yes\n", running.StandardOutput);
    }

    /// <summary>An entry of an access list gives rights that neither the owner nor the mode of a file shows.</summary>
    [Theory]
    [InlineData("everyone allow add_file", true)]
    [InlineData("everyone deny delete", false)]
    public async Task An_access_list_that_lets_others_replace_the_program_stops_the_installation(string entry, bool isRefused)
    {
        await using var machine = await ServiceMachine.StartAsync();
        await machine.RequireRootAsync("chmod", "+a", entry, Host.Programs);
        try
        {
            var installed = await machine.RunBrokerAsync(["service", "install"]);

            Assert.Equal(isRefused ? ExitCodes.UnsafeEnvironment : ExitCodes.Success, installed.ExitCode);
            Assert.Equal(isRefused, installed.Screen.Contains("chmod -N", StringComparison.Ordinal));
            Assert.Equal(!isRefused, await machine.ExistsAsync(Host.ServiceFile));
        }
        finally
        {
            await machine.RequireRootAsync("chmod", "-N", Host.Programs);
        }
    }

    [Fact]
    public async Task The_install_script_puts_the_programs_where_the_service_runs_them()
    {
        await using var release = await OfferedRelease.StartAsync();
        await using var machine = await ServiceMachine.StartAsync();
        await machine.RequireRootAsync("rm", "-rf", ProgramsParent);

        var installed = await release.InstallAsync(machine);
        var files = await machine.FilesBelowAsync(ProgramsParent);
        var path = await machine.RunAsAgentAsync("/usr/libexec/path_helper", "-s");
        var service = await machine.RequireBrokerAsync(["service", "install"]);

        Assert.True(installed.ExitCode == 0, installed.StandardError);
        Assert.Contains($"sudo {ServiceMachine.Broker} service install", installed.StandardOutput);
        Assert.Equal(
            [ProgramsParent, Host.Programs, ServiceMachine.Client, ServiceMachine.Broker],
            files.Select(file => Regex.Match(file, "^root:wheel 755 (.+)$").Groups[1].Value).OrderBy(name => name.Length));
        Assert.Matches($"[\":]{Host.Programs}[\":]", path.StandardOutput);
        Assert.Contains(Host.AdministratorCommand("provision"), service.Screen);
    }

    [Theory]
    [InlineData("chmod +a 'everyone allow add_subdirectory' /opt/tdkd", "has an access control list")]
    [InlineData("chmod +a 'everyone allow add_file' /opt/tdkd/bin && xattr -w sample sample /opt/tdkd/bin", "has an access control list")]
    [InlineData("chmod +a 'everyone deny delete' /opt/tdkd/bin && chgrp staff /opt/tdkd/bin && chmod g+w /opt/tdkd/bin", "can be changed by users other than root")]
    [InlineData("chown nobody /opt/tdkd", "does not belong to root")]
    [InlineData("chmod o+w /opt/tdkd/bin", "can be changed by users other than root")]
    public async Task The_install_script_refuses_a_folder_that_others_can_change(string change, string reason)
    {
        await using var release = await OfferedRelease.StartAsync();
        await using var machine = await ServiceMachine.StartAsync();
        await machine.RequireRootAsync("sh", "-c", $"rm -f {ServiceMachine.Broker} {ServiceMachine.Client} && {change}");

        var refused = await release.InstallAsync(machine);

        Assert.Equal(1, refused.ExitCode);
        Assert.Contains(reason, refused.StandardError);
        Assert.False(await machine.ExistsAsync(ServiceMachine.Broker));
        Assert.False(await machine.ExistsAsync(PathFile));
    }

    [Fact]
    public async Task Before_the_first_key_the_job_is_there_and_nothing_runs()
    {
        await using var machine = await ServiceMachine.StartAsync();

        await machine.RequireBrokerAsync(["service", "install"]);
        var status = await machine.RunAsAgentAsync(ServiceMachine.Broker, "service", "status");

        Assert.True(await Host.IsKnownToTheServiceManagerAsync(machine));
        Assert.NotEqual(0, (await machine.RunAsRootAsync("pgrep", "-U", ServiceHost.Account)).ExitCode);
        Assert.DoesNotContain("failed", status.StandardOutput);
    }

    /// <summary>The published programs as a release on a local server, signed with a key of the test.</summary>
    private sealed class OfferedRelease(LocalReleases server, string script) : IAsyncDisposable
    {
        public static async Task<OfferedRelease> StartAsync()
        {
            using var key = new ThrowawayKey();
            var server = await LocalReleases.StartAsync();
            var release = await SignedRelease.CreateAsync(key);
            server.Offered[release.Version] = release;
            server.Latest = release.Version;
            return new OfferedRelease(server, InstallScript.Trusting(key.PublicPem).Text);
        }

        public async Task<ProcessResult> InstallAsync(ServiceMachine machine)
        {
            var file = $"{machine.SharedFolder()}/install.sh";
            await File.WriteAllTextAsync(file, script, TestContext.Current.CancellationToken);
            return await machine.RunAsRootAsync("env", $"TDKD_INSTALL_BASE_URL={server.BaseUrl}", "sh", file, "--system");
        }

        public ValueTask DisposeAsync() => server.DisposeAsync();
    }
}
