using Tdkd.Contracts;
using Tdkd.E2E.Tests.Support;
using Tdkd.TestSupport;

namespace Tdkd.E2E.Tests.Service;

/// <summary>
/// Whoever decides what is in the folders of the service could decide which identity the next key is encrypted for. So a command
/// of the administrator uses them only when nothing in them can come from somebody else.
/// </summary>
[Collection(ServiceTests.Name)]
public class ServiceFolderTests
{
    private static ServiceHost Host => ServiceMachine.Host;

    private static string Identity => $"{Host.Data}/identity.key";

    private static string Vault => $"{Host.Data}/vault.age";

    [Theory]
    [InlineData("settings")]
    [InlineData("data")]
    [InlineData("run")]
    public async Task A_folder_that_is_a_link_stops_the_installation_before_anything_changes(string name)
    {
        await using var machine = await ServiceMachine.StartAsync();
        var folder = name switch { "settings" => Host.Settings, "data" => Host.Data, _ => Host.Runtime };
        var elsewhere = $"{machine.SharedFolder()}/elsewhere";
        await machine.RequireRootAsync("mkdir", "-m", "700", elsewhere);
        await machine.RequireRootAsync("mkdir", "-p", Path.GetDirectoryName(folder)!);
        await machine.RequireRootAsync("ln", "-s", elsewhere, folder);

        var refused = await machine.RunBrokerAsync(["service", "install"]);

        Assert.True(refused.ExitCode == ExitCodes.UnsafeEnvironment, refused.Screen);
        Assert.Contains($"{folder} is a link", refused.Screen);
        Assert.Contains("Nothing was changed.", refused.Screen);
        Assert.False(await Host.HasAccountAsync(machine));
        Assert.False(await machine.ExistsAsync(Host.ServiceFile));
        Assert.EndsWith($" 700 {elsewhere}", Assert.Single(await machine.FilesBelowAsync(elsewhere)));
    }

    [Theory]
    [InlineData("settings")]
    [InlineData("data")]
    public async Task A_folder_of_another_account_stops_the_installation_before_anything_changes(string name)
    {
        await using var machine = await ServiceMachine.StartAsync();
        var folder = name == "settings" ? Host.Settings : Host.Data;
        await machine.RequireRootAsync("mkdir", "-p", folder);
        await machine.RequireRootAsync("chown", machine.Agent, folder);

        var refused = await machine.RunBrokerAsync(["service", "install"]);

        Assert.True(refused.ExitCode == ExitCodes.UnsafeEnvironment, refused.Screen);
        Assert.Contains($"{folder} belongs to another account", refused.Screen);
        Assert.Contains("Nothing was changed. Find out who made it before you move it away", refused.Screen);
        Assert.False(await Host.HasAccountAsync(machine));
        Assert.False(await machine.ExistsAsync(Host.ServiceFile));
        Assert.False(await machine.ExistsAsync(ServiceMachine.AllowedUsers));
    }

    /// <summary>The key would be encrypted for whoever made the identity.</summary>
    [Fact]
    public async Task A_vault_or_an_identity_of_somebody_else_gets_no_key()
    {
        await using var machine = await ServiceMachine.StartAsync();
        await machine.RequireBrokerAsync(["service", "install"]);

        // The agent made a file that the service could read, and it got into the folder somehow.
        await machine.RequireRootAsync("sh", "-c", $"echo sample > '{Identity}' && chown {machine.Agent} '{Identity}' && chmod 644 '{Identity}'");
        await RequireRefusedAsync("belongs to another account");

        // A link is no better when it leads to a file of the service.
        var elsewhere = machine.SharedFolder();
        await machine.RequireRootAsync("sh", "-c", $"mv '{Identity}' {elsewhere}/identity.key && chown {ServiceHost.Account} {elsewhere}/identity.key");
        await machine.RequireRootAsync("ln", "-s", $"{elsewhere}/identity.key", Identity);
        await RequireRefusedAsync($"{Identity} is a link");

        // And neither is the whole folder.
        await machine.RequireRootAsync("rm", "-rf", Host.Data);
        await machine.RequireRootAsync("ln", "-s", elsewhere, Host.Data);
        await RequireRefusedAsync($"{Host.Data} is a link");
        Assert.False(await machine.ExistsAsync(Vault));

        async Task RequireRefusedAsync(string reason)
        {
            // Nobody types a key: the program refuses before it asks for one.
            var refused = await machine.RunBrokerAsync(
                ["provision", "--profile", ServiceMachine.Profile, "--provider", "openrouter"]);
            Assert.True(refused.ExitCode == ExitCodes.UnsafeEnvironment, refused.Screen);
            Assert.Contains(reason, refused.Screen);
            Assert.False(await machine.ExistsAsync(Vault));
        }
    }

    [Fact]
    public async Task Removing_the_service_does_not_follow_a_link()
    {
        await using var machine = await ServiceMachine.StartAsync();
        await machine.RequireBrokerAsync(["service", "install"]);
        var elsewhere = $"{machine.SharedFolder()}/elsewhere";
        await machine.RequireRootAsync("mv", Host.Settings, elsewhere);
        await machine.RequireRootAsync("ln", "-s", elsewhere, Host.Settings);
        var before = await machine.FilesBelowAsync(elsewhere);

        var refused = await machine.RunBrokerAsync(["service", "uninstall"]);

        Assert.True(refused.ExitCode == ExitCodes.UnsafeEnvironment, refused.Screen);
        Assert.Contains($"{Host.Settings} is a link", refused.Screen);
        Assert.Equal(before, await machine.FilesBelowAsync(elsewhere));
        Assert.True(await Host.IsKnownToTheServiceManagerAsync(machine));
    }

    /// <summary>An administrator may close the folder in another way than the installation does.</summary>
    [Theory]
    [InlineData("700", true)]
    [InlineData("710", false)]
    [InlineData("750", false)]
    public async Task Who_may_not_look_into_the_folder_still_sees_the_state_of_the_service(string mode, bool isKnown)
    {
        await using var machine = await ServiceMachine.StartAsync();
        await machine.RequireBrokerAsync(["service", "install", "--user", machine.Agent]);
        await machine.ProvisionAsync(SentinelKey.Create());
        await machine.RequireRootAsync("chmod", mode, Host.Data);

        var shown = await machine.RunAsAgentAsync(ServiceMachine.Broker, "service", "status");
        var ofRoot = await machine.RequireBrokerAsync(["service", "status"]);

        var text = $"{shown.ExitCode}\n{shown.StandardOutput}{shown.StandardError}";
        Assert.True(shown.ExitCode == ExitCodes.Success, text);
        Assert.Matches(@"Running:\s+yes", shown.StandardOutput);
        Assert.Contains(machine.Agent, shown.StandardOutput);
        Assert.True(isKnown != shown.StandardOutput.Contains("could not be examined", StringComparison.Ordinal), text);
        Assert.True(isKnown != shown.StandardOutput.Contains(Host.AdministratorCommand("service status"), StringComparison.Ordinal), text);
        Assert.DoesNotContain("could not be examined", ofRoot.Screen);
    }

    /// <summary>A list that cannot be read is not a list without an entry, neither for somebody who asks nor for the service.</summary>
    [Fact]
    public async Task A_list_of_users_that_cannot_be_read_is_not_taken_for_an_empty_one()
    {
        await using var upstream = await SystemOne.StartAsync();
        var (machine, _) = await ServiceMachine.StartWithEndpointAsync(upstream.Origin);
        await using var cleanup = machine;
        await machine.RequireRootAsync("chmod", "600", ServiceMachine.AllowedUsers);

        var shown = await machine.RunAsAgentAsync(ServiceMachine.Broker, "service", "status");
        var ofRoot = await machine.RequireBrokerAsync(["service", "status"]);

        var text = $"{shown.ExitCode}\n{shown.StandardOutput}{shown.StandardError}";
        Assert.True(shown.ExitCode == ExitCodes.Success, text);
        Assert.Matches(@"Running:\s+yes", shown.StandardOutput);
        Assert.Matches(@"Users:\s+not known", shown.StandardOutput);
        Assert.Contains($"'{ServiceMachine.AllowedUsers}' is denied", shown.StandardOutput);
        Assert.Contains(Host.AdministratorCommand("service status"), shown.StandardOutput);
        Assert.Matches($@"Users:\s+{machine.Agent}", ofRoot.Screen);

        // The service reads the list when it starts.
        Assert.False(await Host.RestartAsync(machine));
        var log = await machine.LogAsync();
        Assert.Contains("does not say who may use the service", log);
        Assert.Contains($"'{ServiceMachine.AllowedUsers}' is denied", log);
        Assert.Equal(ExitCodes.BrokerLocked, (await machine.AskAsync()).ExitCode);
        Assert.Empty(upstream.Requests);

        // The next installation opens the list again and keeps who is on it.
        await machine.RequireBrokerAsync(["service", "install"]);
        Assert.Equal(ExitCodes.Success, (await machine.AskAsync()).ExitCode);
    }

    /// <summary>Some systems have the folder of their programs somewhere else, and a link of root leads there.</summary>
    [Fact]
    public async Task A_link_to_the_programs_is_accepted_when_only_root_can_change_it()
    {
        await using var upstream = await SystemOne.StartAsync();
        await using var machine = await ServiceMachine.StartAsync();
        var elsewhere = $"{Host.Programs}-sample";
        await machine.RequireRootAsync("mv", Host.Programs, elsewhere);
        try
        {
            await machine.RequireRootAsync("ln", "-s", Path.GetFileName(elsewhere), Host.Programs);
            await machine.RequireRootAsync("chown", "-h", machine.Agent, Host.Programs);
            var refused = await machine.RunBrokerAsync(["service", "install", "--user", machine.Agent]);

            Assert.True(refused.ExitCode == ExitCodes.UnsafeEnvironment, refused.Screen);
            Assert.Contains($"can change {Host.Programs}", refused.Screen);
            Assert.False(await machine.ExistsAsync(Host.ServiceFile));

            await machine.RequireRootAsync("chown", "-h", "0", Host.Programs);
            await machine.SetUpAsync(upstream.Origin);

            Assert.Equal(ExitCodes.Success, (await machine.AskAsync()).ExitCode);
            Assert.Contains($"{Host.Programs}/tdkd-broker", await machine.RequireRootAsync("cat", Host.ServiceFile));
        }
        finally
        {
            await machine.RequireRootAsync("sh", "-c", $"rm -f '{Host.Programs}' && mv '{elsewhere}' '{Host.Programs}'");
        }
    }

    /// <summary>A copy made with sudo belongs to root, so the service cannot open it until an installation hands it over.</summary>
    [Fact]
    public async Task A_vault_that_an_administrator_copied_back_serves_after_the_next_installation()
    {
        await using var upstream = await SystemOne.StartAsync();
        var (machine, key) = await ServiceMachine.StartWithEndpointAsync(upstream.Origin);
        await using var cleanup = machine;
        var backup = $"{machine.SharedFolder()}/backup";
        await machine.RequireRootAsync("cp", "-R", Host.Data, backup);
        await machine.RequireRootAsync(
            "sh", "-c", $"cd '{Host.Data}' && rm vault.age identity.* && cp {backup}/vault.age {backup}/identity.* . && chmod 644 vault.age");

        var refused = await machine.RunBrokerAsync(["key", "list", "--service"]);
        var installed = await machine.RequireBrokerAsync(["service", "install"]);
        var files = await machine.FilesBelowAsync(Host.Data);

        Assert.True(refused.ExitCode == ExitCodes.UnsafeEnvironment, refused.Screen);
        Assert.Contains("belongs to root", refused.Screen);
        Assert.Contains(Host.AdministratorCommand("service install"), refused.Screen);
        Assert.Contains("It is running.", installed.Screen);
        Assert.Contains(files, file => file.EndsWith("/vault.age", StringComparison.Ordinal));
        Assert.All(files, file => Assert.Matches(
            $"^{ServiceHost.Account}:{ServiceHost.Account} (700 {Host.Data}|600 {Host.Data}/.+)$", file));
        Assert.Equal(ExitCodes.Success, (await machine.AskAsync()).ExitCode);
        Assert.Equal(key.Value, Assert.Single(upstream.Requests).Headers["x-api-key"]);
    }
}
