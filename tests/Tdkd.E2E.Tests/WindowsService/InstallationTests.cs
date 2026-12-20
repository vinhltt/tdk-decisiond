using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32;
using Tdkd.Contracts;
using Tdkd.Contracts.Protocol;
using Tdkd.E2E.Tests.Support;
using Tdkd.TestSupport.Pty;

namespace Tdkd.E2E.Tests.WindowsService;

/// <summary>Installing and removing the service.</summary>
[Collection(ServiceTests.Name)]
[SupportedOSPlatform("windows")]
public sealed class InstallationTests
{
    private const string VaultQuestion = "Delete the vault of the service with all its keys too? [y/N] ";

    private static readonly SecurityIdentifier Administrators = new(WellKnownSidType.BuiltinAdministratorsSid, null);
    private static readonly SecurityIdentifier LocalSystem = new(WellKnownSidType.LocalSystemSid, null);

    [Fact]
    public async Task The_service_runs_the_protected_program_under_its_own_account_and_starts_with_the_system()
    {
        await using var upstream = await SystemOne.StartAsync();
        await using var machine = await ServiceMachine.StartAsync();

        await machine.RequireBrokerAsync(["service", "install", "--user", machine.Agent.Name]);
        var withoutKey = await ServiceMachine.RequireAsync("sc.exe", "qc", ServiceMachine.Service);
        var stateWithoutKey = await ServiceMachine.StateAsync();
        await machine.SetUpAsync(upstream.Origin);
        var configuration = await ServiceMachine.RequireAsync("sc.exe", "qc", ServiceMachine.Service);
        var privileges = await ServiceMachine.RequireAsync("sc.exe", "qprivs", ServiceMachine.Service);

        // There is nothing to serve before the first key.
        Assert.Contains("DEMAND_START", withoutKey);
        Assert.Equal("STOPPED", stateWithoutKey);
        Assert.Contains("AUTO_START", configuration);
        Assert.Contains($"\"{ServiceMachine.Broker}\" service run", configuration);
        Assert.Contains($@"NT SERVICE\{ServiceMachine.Service}", configuration);
        Assert.Contains("SeChangeNotifyPrivilege", privileges);
        Assert.Equal("RUNNING", await ServiceMachine.StateAsync());
    }

    [Fact]
    public async Task Removing_the_service_leaves_nothing_of_the_broker_behind()
    {
        var profile = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.Windows), "ServiceProfiles", ServiceMachine.Service);
        await using var upstream = await SystemOne.StartAsync();
        var (machine, _) = await ServiceMachine.StartWithEndpointAsync(upstream.Origin);
        await using var cleanup = machine;
        await machine.RequireAnswerAsync();

        await machine.RequireBrokerAsync(["service", "uninstall"], PtyStep.TypeText(VaultQuestion, "y\r"));

        Assert.False(Directory.Exists(ServiceMachine.Settings), ServiceMachine.Settings);
        Assert.Equal(
            ServiceMachine.NoSuchService, (await ServiceMachine.RunAsync("sc.exe", "query", ServiceMachine.Service)).ExitCode);
        Assert.False(HasKey($@"SYSTEM\CurrentControlSet\Services\{ServiceMachine.Service}"), "The service is still registered");
        Assert.False(
            HasKey($@"SYSTEM\CurrentControlSet\Services\EventLog\Application\{ServiceMachine.Service}"), "The event log names it");

        // Windows keeps the folder that it made for the account.
        Assert.True(Directory.Exists(profile), profile);
        Assert.DoesNotContain(
            Directory.EnumerateFileSystemEntries(
                profile, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }),
            entry => Path.GetRelativePath(profile, entry).Contains("tdkd", StringComparison.OrdinalIgnoreCase));
        var status = await machine.RunAsAgentAsync(ServiceMachine.Broker, "service", "status");
        Assert.Contains("not installed", status.StandardOutput);
        Assert.Contains($"& \"{ServiceMachine.Broker}\" service install", status.StandardOutput);

        static bool HasKey(string path)
        {
            using var key = Registry.LocalMachine.OpenSubKey(path);
            return key is not null;
        }
    }

    [Fact]
    public async Task A_vault_that_stays_belongs_to_administrators_and_serves_again_after_the_next_installation()
    {
        await using var upstream = await SystemOne.StartAsync();
        var (machine, key) = await ServiceMachine.StartWithEndpointAsync(upstream.Origin);
        await using var cleanup = machine;

        // Enter alone keeps the vault.
        await machine.RequireBrokerAsync(["service", "uninstall"], PtyStep.TypeText(VaultQuestion, "\r"));
        var kept = Directory.GetFiles(ServiceMachine.Data);
        Assert.Contains(kept, file => Path.GetFileName(file) == "vault.age");
        Assert.All(kept, file => Assert.Empty(AccountsWithAccess(file).Except([Administrators, LocalSystem])));

        var reinstalled = await machine.RequireBrokerAsync(["service", "install", "--user", machine.Agent.Name]);

        Assert.Contains("It is running.", reinstalled.Screen);
        AssertClosedFiles();
        await machine.RequireAnswerAsync();
        Assert.Equal(key.Value, Assert.Single(upstream.Requests).Headers["x-api-key"]);
    }

    [Fact]
    public async Task Every_command_of_the_administrator_leaves_the_files_to_the_service()
    {
        await using var upstream = await SystemOne.StartAsync();
        var (machine, _) = await ServiceMachine.StartWithEndpointAsync(upstream.Origin);
        await using var cleanup = machine;
        AssertClosedFiles();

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
            AssertClosedFiles();
        }

        // The service opened the changed vault, and the list of users stayed although the last command named none.
        await machine.RequireAnswerAsync();
        Assert.Contains(
            "used today: 1 of 50 requests", (await machine.RunAsAgentAsync(ServiceMachine.Client, "status")).StandardOutput);
    }

    [Fact]
    public async Task A_program_that_others_can_replace_gets_no_rights()
    {
        await using var machine = await ServiceMachine.StartAsync();
        var elsewhere = machine.SharedFile("tdkd-broker.exe");
        File.Copy(ServiceMachine.Broker, elsewhere);

        string[][] commands =
        [
            ["service", "install"], ["service", "uninstall"], ["key", "list", "--service"],
            ["provision", "--profile", ServiceMachine.Profile, "--provider", "openrouter"],
        ];
        foreach (var command in commands)
        {
            var refused = await machine.RunInTerminalAsync(elsewhere, command);

            Assert.True(refused.ExitCode == ExitCodes.InvalidUsage, refused.Screen);
            var message = refused.Screen.ReplaceLineEndings("");
            Assert.Contains($"Do not run {elsewhere} as administrator", message);
            Assert.Contains("'-System'", message);
            Assert.Contains($"& \"{ServiceMachine.Broker}\"", message);
        }

        await ServiceMachine.RequireAsync("icacls.exe", ServiceMachine.Broker, "/grant", "*S-1-5-32-545:M");
        var writable = await machine.RunBrokerAsync(["service", "install"]);

        Assert.Equal(ExitCodes.UnsafeEnvironment, writable.ExitCode);
        Assert.Contains($"can change {ServiceMachine.Broker}", writable.Screen);
        Assert.Equal(
            ServiceMachine.NoSuchService, (await ServiceMachine.RunAsync("sc.exe", "query", ServiceMachine.Service)).ExitCode);
        Assert.False(Directory.Exists(ServiceMachine.Settings), ServiceMachine.Settings);
    }

    /// <summary>Every user may create folders in ProgramData, and who created one stays its owner.</summary>
    [Fact]
    public async Task A_folder_that_another_user_put_there_first_is_not_taken_over()
    {
        await using var machine = await ServiceMachine.StartAsync();
        var created = await machine.RunAsAgentAsync("cmd.exe", "/c", "mkdir", ServiceMachine.Settings);
        Assert.True(created.ExitCode == 0, created.StandardError);

        var refused = await machine.RunBrokerAsync(["service", "install"]);

        Assert.Equal(ExitCodes.UnsafeEnvironment, refused.ExitCode);
        Assert.Contains($"{ServiceMachine.Settings} belongs to another account", refused.Screen);
        Assert.Equal(
            ServiceMachine.NoSuchService, (await ServiceMachine.RunAsync("sc.exe", "query", ServiceMachine.Service)).ExitCode);
        Assert.Empty(Directory.EnumerateFileSystemEntries(ServiceMachine.Settings));
    }

    [Fact]
    public async Task Without_a_terminal_nothing_is_installed()
    {
        await using var machine = await ServiceMachine.StartAsync();

        var refused = await NoControllingTerminal.RunAsync(
            ServiceMachine.Broker, ["service", "install", "--user", machine.Agent.Name]);

        Assert.Equal(ExitCodes.NoTerminal, refused.ExitCode);
        Assert.False(Directory.Exists(ServiceMachine.Settings), ServiceMachine.Settings);
    }

    [Fact]
    public async Task Without_a_name_the_user_who_is_logged_on_may_use_the_service()
    {
        await using var machine = await ServiceMachine.StartAsync();

        var installed = await machine.RequireBrokerAsync(["service", "install"]);
        var unknown = await machine.RunBrokerAsync(["service", "install", "--user", "sample-nobody"]);
        var group = await machine.RunBrokerAsync(["service", "install", "--user", "Administrators"]);

        Assert.Matches($@"Users who may use it: \S+\\{Environment.UserName}\s", installed.Screen);
        Assert.Contains($"& \"{ServiceMachine.Broker}\" provision", installed.Screen);
        Assert.Equal((ExitCodes.InvalidUsage, ExitCodes.InvalidUsage), (unknown.ExitCode, group.ExitCode));
        Assert.Contains("no user of a name given with --user", unknown.Screen);
        Assert.Contains($@"\{Environment.UserName}", File.ReadAllText(Path.Combine(ServiceMachine.Settings, "allowed-users")));
    }

    /// <summary>Only the manager of services can start the program as a service, whoever asks for it.</summary>
    [Fact]
    public async Task The_command_of_the_service_does_nothing_when_a_person_runs_it()
    {
        await using var machine = await ServiceMachine.StartAsync();

        var administrator = await machine.RunBrokerAsync(["service", "run"]);
        var agent = await machine.RunAsAgentAsync(ServiceMachine.Broker, "service", "run");

        Assert.Equal((ExitCodes.UnsafeEnvironment, ExitCodes.UnsafeEnvironment), (administrator.ExitCode, agent.ExitCode));
        Assert.Contains("Only the service manager of Windows runs this command", administrator.Screen);
        Assert.Contains("Only the service manager of Windows runs this command", agent.StandardError);
    }

    /// <summary>Nobody but administrators, the system and the service can open what is in the data folder.</summary>
    private static void AssertClosedFiles()
    {
        var service = BrokerPipe.AccountOfService(ServiceMachine.Service);
        var files = Directory.GetFiles(ServiceMachine.Data);
        Assert.Contains(files, file => Path.GetFileName(file) == "vault.age");
        Assert.Contains(files, file => Path.GetFileName(file) == "identity.dpapi");
        Assert.All(files, file =>
        {
            var accounts = AccountsWithAccess(file);
            Assert.Contains(service, accounts);
            Assert.Empty(accounts.Except([Administrators, LocalSystem, service]));
            var owner = new FileInfo(file).GetAccessControl(AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier));
            Assert.True(owner == Administrators || owner == service, $"{file} belongs to {owner}");
        });
    }

    /// <summary>Everybody who can do more than ask for size and date. The entry for the owner takes rights away.</summary>
    private static IEnumerable<SecurityIdentifier> AccountsWithAccess(string file)
    {
        const FileSystemRights harmless = FileSystemRights.ReadAttributes | FileSystemRights.Synchronize;
        var ownerRights = new SecurityIdentifier("S-1-3-4");
        return new FileInfo(file).GetAccessControl(AccessControlSections.Access)
            .GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>()
            .Where(rule => rule.AccessControlType == AccessControlType.Allow && (rule.FileSystemRights & ~harmless) != 0)
            .Select(rule => (SecurityIdentifier)rule.IdentityReference)
            .Where(account => account != ownerRights)
            .Distinct();
    }
}
