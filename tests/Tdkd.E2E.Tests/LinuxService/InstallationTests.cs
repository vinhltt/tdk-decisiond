using Tdkd.Contracts;
using Tdkd.E2E.Tests.Support;
using Tdkd.TestSupport;
using Tdkd.TestSupport.Pty;

namespace Tdkd.E2E.Tests.LinuxService;

/// <summary>Installing and removing the service on a system that systemd runs.</summary>
[Collection(ServiceTests.Name)]
public class InstallationTests
{
    private const string VaultQuestion = "Delete the vault of the service with all its keys too? [y/N] ";

    [Fact]
    public async Task Removing_the_service_leaves_nothing_behind()
    {
        await using var upstream = await SystemOne.StartAsync();
        var (machine, _) = await ServiceMachine.StartWithEndpointAsync(upstream.Origin);
        await using var cleanup = machine;

        await machine.RequireBrokerAsync(["service", "uninstall"], PtyStep.TypeText(VaultQuestion, "y\n"));

        Assert.All(
            [ServiceMachine.UnitFile, ServiceMachine.Data, ServiceMachine.Settings, ServiceMachine.Runtime],
            path => Assert.False(Exists(path), path));
        Assert.Equal(2, (await machine.RunAsRootAsync("getent", "passwd", ServiceMachine.Account)).ExitCode);
        Assert.Equal(2, (await machine.RunAsRootAsync("getent", "group", ServiceMachine.Account)).ExitCode);
        Assert.Empty((await machine.RunAsRootAsync("systemctl", "list-unit-files", "tdkd*", "--no-legend")).StandardOutput);
        Assert.Contains(
            "not installed", (await machine.RunAsAgentAsync(ServiceMachine.Broker, "service", "status")).StandardOutput);

        bool Exists(string path) => machine.ExistsAsync(path).GetAwaiter().GetResult();
    }

    [Fact]
    public async Task A_vault_that_stays_belongs_to_root_and_serves_again_after_the_next_installation()
    {
        await using var upstream = await SystemOne.StartAsync();
        var (machine, key) = await ServiceMachine.StartWithEndpointAsync(upstream.Origin);
        await using var cleanup = machine;

        // Enter alone keeps the vault.
        await machine.RequireBrokerAsync(["service", "uninstall"], PtyStep.TypeText(VaultQuestion, "\n"));
        var kept = await machine.FilesBelowAsync(ServiceMachine.Data);
        var reinstalled = await machine.RequireBrokerAsync(["service", "install", "--user", machine.Agent]);

        Assert.Contains($"root:root 700 {ServiceMachine.Data}", kept);
        Assert.Contains($"root:root 600 {ServiceMachine.Data}/vault.age", kept);
        Assert.All(kept, file => Assert.StartsWith("root:root ", file));
        Assert.Contains("It is running.", reinstalled.Screen);
        await AssertOwnFilesAsync(machine);
        Assert.Equal(ExitCodes.Success, (await machine.AskAsync()).ExitCode);
        Assert.Equal(key.Value, Assert.Single(upstream.Requests).Headers["x-api-key"]);
    }

    [Fact]
    public async Task Every_command_of_the_administrator_leaves_the_files_to_the_service()
    {
        await using var upstream = await SystemOne.StartAsync();
        var (machine, _) = await ServiceMachine.StartWithEndpointAsync(upstream.Origin);
        await using var cleanup = machine;
        await AssertOwnFilesAsync(machine);

        string[] target = ["--profile", ServiceMachine.Profile, "--provider", ServiceMachine.Endpoint, "--service"];
        string[][] commands =
        [
            ["budget", "set", "--requests-per-day", "50", .. target],
            ["model", "allow", "sample-model-1", .. target],
            ["model", "allow", "--any", .. target],
            ["profile", "set-provider", ServiceMachine.Profile, ServiceMachine.Endpoint, "--service"],
            ["profile", "add", "sample-other", "--service"],
            ["key", "list", "--service"],
            ["service", "install"],
        ];
        foreach (var command in commands)
        {
            await machine.RequireBrokerAsync(command);
            await AssertOwnFilesAsync(machine);
        }

        // The service opened the changed vault, and the list of users stayed although the last command named none.
        Assert.Equal(ExitCodes.Success, (await machine.AskAsync()).ExitCode);
        Assert.Contains(
            "used today: 1 of 50 requests", (await machine.RunAsAgentAsync(ServiceMachine.Client, "status")).StandardOutput);
    }

    [Fact]
    public async Task A_program_that_others_can_replace_is_not_installed()
    {
        await using var machine = await ServiceMachine.StartAsync();

        var elsewhere = machine.SharedFolder();
        await machine.RequireRootAsync("cp", ServiceMachine.Broker, elsewhere);
        var fromElsewhere = await machine.RunAsRootInTerminalAsync($"{elsewhere}/tdkd-broker", "service", "install");
        await machine.RequireRootAsync("chmod", "o+w", ServiceMachine.Broker);
        var writable = await machine.RunBrokerAsync(["service", "install"]);

        Assert.Equal(ExitCodes.InvalidUsage, fromElsewhere.ExitCode);
        Assert.Contains("--system", fromElsewhere.Screen);
        Assert.Equal(ExitCodes.UnsafeEnvironment, writable.ExitCode);
        Assert.Contains($"Another user can change {ServiceMachine.Broker}", writable.Screen);
        Assert.False(await machine.ExistsAsync(ServiceMachine.UnitFile));
        Assert.Equal(2, (await machine.RunAsRootAsync("getent", "passwd", ServiceMachine.Account)).ExitCode);
    }

    [Fact]
    public async Task Only_an_administrator_at_a_terminal_installs_the_service()
    {
        await using var machine = await ServiceMachine.StartAsync();

        var withoutTerminal = await NoControllingTerminal.RunAsync(
            "sudo", ["-n", ServiceMachine.Broker, "service", "install", "--user", machine.Agent], new ProcessOptions());
        var withoutRights = await PtyHarness.RunAsync(new PtyCommand(ServiceMachine.Broker, ["service", "install"]));

        Assert.Equal(ExitCodes.NoTerminal, withoutTerminal.ExitCode);
        Assert.Equal(ExitCodes.InvalidUsage, withoutRights.ExitCode);
        Assert.Contains("with sudo", withoutRights.Screen);
        Assert.False(await machine.ExistsAsync(ServiceMachine.UnitFile));
    }

    [Fact]
    public async Task Without_a_name_the_user_who_called_sudo_may_use_the_service()
    {
        await using var machine = await ServiceMachine.StartAsync();

        var installed = await machine.RequireBrokerAsync(["service", "install"]);

        Assert.Contains($"Users who may use it: {Environment.UserName}", installed.Screen);
        Assert.Contains("sudo tdkd-broker provision", installed.Screen);
        Assert.Equal(
            $"root:root 644 {ServiceMachine.Settings}/allowed-users",
            Assert.Single(await machine.FilesBelowAsync($"{ServiceMachine.Settings}/allowed-users")));
    }

    private static async Task AssertOwnFilesAsync(ServiceMachine machine)
    {
        var files = await machine.FilesBelowAsync(ServiceMachine.Data);
        Assert.Contains(files, file => file.EndsWith("/vault.age", StringComparison.Ordinal));
        Assert.All(files, file => Assert.Matches(
            $"^{ServiceMachine.Account}:{ServiceMachine.Account} (700 {ServiceMachine.Data}|600 {ServiceMachine.Data}/.+)$", file));
    }
}
