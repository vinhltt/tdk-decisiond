using Tdkd.Contracts;
using Tdkd.E2E.Tests.Support;
using Tdkd.TestSupport;
using Tdkd.TestSupport.Pty;

namespace Tdkd.E2E.Tests.Service;

/// <summary>Installing and removing the service on a real system.</summary>
[Collection(ServiceTests.Name)]
public class InstallationTests
{
    private const string VaultQuestion = "Delete the vault of the service with all its keys too? [y/N] ";

    private static ServiceHost Host => ServiceMachine.Host;

    [Fact]
    public async Task Removing_the_service_leaves_nothing_behind()
    {
        await using var upstream = await SystemOne.StartAsync();
        var (machine, _) = await ServiceMachine.StartWithEndpointAsync(upstream.Origin);
        await using var cleanup = machine;

        await machine.RequireBrokerAsync(["service", "uninstall"], PtyStep.TypeText(VaultQuestion, "y\n"));

        foreach (var path in (string[])[Host.ServiceFile, Host.Data, Host.Settings, Host.Runtime])
        {
            Assert.False(await machine.ExistsAsync(path), path);
        }

        Assert.False(await Host.HasAccountAsync(machine));
        Assert.False(await Host.IsKnownToTheServiceManagerAsync(machine));
        Assert.Contains(
            "not installed", (await machine.RunAsAgentAsync(ServiceMachine.Broker, "service", "status")).StandardOutput);
    }

    [Fact]
    public async Task A_vault_that_stays_belongs_to_root_and_serves_again_after_the_next_installation()
    {
        await using var upstream = await SystemOne.StartAsync();
        var (machine, key) = await ServiceMachine.StartWithEndpointAsync(upstream.Origin);
        await using var cleanup = machine;

        // Enter alone keeps the vault.
        await machine.RequireBrokerAsync(["service", "uninstall"], PtyStep.TypeText(VaultQuestion, "\n"));
        var kept = await machine.FilesBelowAsync(Host.Data);
        var hasAccount = await Host.HasAccountAsync(machine);
        var reinstalled = await machine.RequireBrokerAsync(["service", "install", "--user", machine.Agent]);

        Assert.False(hasAccount);
        Assert.Contains($"{Host.OwnerOfKeptVault} 700 {Host.Data}", kept);
        Assert.Contains($"{Host.OwnerOfKeptVault} 600 {Host.Data}/vault.age", kept);
        Assert.All(kept, file => Assert.StartsWith($"{Host.OwnerOfKeptVault} ", file));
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

        Assert.Equal(ExitCodes.UnsafeEnvironment, fromElsewhere.ExitCode);
        Assert.Contains("--system", fromElsewhere.Screen);
        Assert.Equal(ExitCodes.UnsafeEnvironment, writable.ExitCode);
        Assert.Contains($"users other than root can change {ServiceMachine.Broker}", writable.Screen);
        Assert.False(await machine.ExistsAsync(Host.ServiceFile));
        Assert.False(await Host.HasAccountAsync(machine));
    }

    [Fact]
    public async Task A_program_that_others_can_replace_does_not_change_the_service_either()
    {
        await using var upstream = await SystemOne.StartAsync();
        var (machine, _) = await ServiceMachine.StartWithEndpointAsync(upstream.Origin);
        await using var cleanup = machine;
        var process = await machine.ProcessIdAsync();
        var program = $"{machine.SharedFolder()}/tdkd-broker";
        await machine.RequireRootAsync("cp", ServiceMachine.Broker, program);

        // Nobody types a key: the program refuses before it asks for one.
        string[][] commands =
        [
            ["provision", "--profile", ServiceMachine.Profile, "--provider", "openrouter"],
            ["key", "list", "--service"],
            ["service", "uninstall"],
        ];
        foreach (var command in commands)
        {
            var refused = await machine.RunAsRootInTerminalAsync([program, .. command]);

            Assert.Equal(ExitCodes.UnsafeEnvironment, refused.ExitCode);
            Assert.Contains("users other than root can change", refused.Screen);
        }

        Assert.Equal(process, await machine.ProcessIdAsync());
        Assert.Equal(ExitCodes.Success, (await machine.AskAsync()).ExitCode);
    }

    /// <summary>The groups of root open files that are closed to the service, so a link to one would lead somewhere.</summary>
    [Fact]
    public async Task A_command_that_acts_as_the_service_gives_up_the_groups_of_root_as_well()
    {
        await using var machine = await ServiceMachine.StartAsync();
        await machine.RequireBrokerAsync(["service", "install"]);
        await machine.ProvisionAsync(SentinelKey.Create());
        IReadOnlyList<uint> groups = [];

        // The command waits for the key with the vault open, and somebody cancels it.
        var cancelled = await machine.RunBrokerAsync(
            [
                "endpoint", "add", ServiceMachine.Endpoint, "--profile", ServiceMachine.Profile, "--origin", "http://127.0.0.1:9",
                "--format", "systemone", "--auth-header", "x-api-key", "--service",
            ],
            PtyStep.TypeFromScreen("Enter for none): ", _ =>
            {
                groups = Task.Run(ReadGroupsAsync).GetAwaiter().GetResult();
                return "\u0003";
            }));

        Assert.NotEqual(ExitCodes.Success, cancelled.ExitCode);
        Assert.Equal([await Host.AccountGroupAsync(machine)], groups);

        async Task<IReadOnlyList<uint>> ReadGroupsAsync()
        {
            var service = await machine.ProcessIdAsync();
            var acting = (await machine.RequireRootAsync("pgrep", "-u", ServiceHost.Account))
                .Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).Except([service]);
            return await Host.GroupsOfAsync(machine, Assert.Single(acting));
        }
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
        Assert.False(await machine.ExistsAsync(Host.ServiceFile));
    }

    [Fact]
    public async Task Without_a_name_the_user_who_called_sudo_may_use_the_service()
    {
        await using var machine = await ServiceMachine.StartAsync();

        var installed = await machine.RequireBrokerAsync(["service", "install"]);

        Assert.Contains($"Users who may use it: {Environment.UserName}", installed.Screen);
        Assert.Contains(Host.AdministratorCommand("provision"), installed.Screen);
        Assert.Equal(
            $"{Host.OwnerOfSettings} 644 {ServiceMachine.AllowedUsers}",
            Assert.Single(await machine.FilesBelowAsync(ServiceMachine.AllowedUsers)));
    }

    private static async Task AssertOwnFilesAsync(ServiceMachine machine)
    {
        var files = await machine.FilesBelowAsync(Host.Data);
        Assert.Contains(files, file => file.EndsWith("/vault.age", StringComparison.Ordinal));
        Assert.All(files, file => Assert.Matches(
            $"^{ServiceHost.Account}:{ServiceHost.Account} (700 {Host.Data}|600 {Host.Data}/.+)$", file));
    }
}
