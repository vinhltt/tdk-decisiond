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

    [Fact]
    public async Task A_folder_of_another_account_stops_the_installation_before_anything_changes()
    {
        await using var machine = await ServiceMachine.StartAsync();
        await machine.RequireRootAsync("mkdir", "-p", Host.Data);
        await machine.RequireRootAsync("chown", machine.Agent, Host.Data);

        var refused = await machine.RunBrokerAsync(["service", "install"]);

        Assert.True(refused.ExitCode == ExitCodes.UnsafeEnvironment, refused.Screen);
        Assert.Contains("belongs to another account", refused.Screen);
        Assert.Contains("Nothing was changed.", refused.Screen);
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
