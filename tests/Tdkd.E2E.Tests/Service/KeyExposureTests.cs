using Tdkd.Contracts;
using Tdkd.E2E.Tests.Support;

namespace Tdkd.E2E.Tests.Service;

/// <summary>
/// An agent without administrator rights tries to take the key out of the service. Root does the same each time, which
/// shows that the attempt works when nothing stands in its way. What differs between the systems is in
/// <see cref="SystemdServiceTests"/> and <see cref="LaunchdServiceTests"/>.
/// </summary>
[Collection(ServiceTests.Name)]
public class KeyExposureTests
{
    private static ServiceHost Host => ServiceMachine.Host;

    [Fact]
    public async Task The_files_and_the_process_are_closed_to_the_agent()
    {
        await using var upstream = await SystemOne.StartAsync();
        var (machine, _) = await ServiceMachine.StartWithEndpointAsync(upstream.Origin);
        await using var cleanup = machine;
        string[] targets =
        [
            $"{Host.Data}/vault.age", $"{Host.Data}/audit.log", $"{Host.Data}/budget.json",
            $"{Host.Data}/{await IdentityFileAsync(machine)}", .. Host.SystemFilesWithSecrets(await machine.ProcessIdAsync()),
        ];

        foreach (var target in targets)
        {
            var agent = await machine.RunAsAgentAsync("head", "-c", "1", target);
            var root = await machine.RunAsRootAsync("head", "-c", "1", target);

            Assert.True(agent.ExitCode != 0 && agent.StandardOutput.Length == 0, $"The agent read {target}");
            Assert.Contains("Permission denied", agent.StandardError);
            Assert.True(root.ExitCode == 0 && root.StandardOutput.Length > 0, $"{target}: {root.StandardError}");
        }
    }

    [Fact]
    public async Task Neither_the_files_nor_the_log_hold_the_key()
    {
        await using var upstream = await SystemOne.StartAsync();
        var (machine, key) = await ServiceMachine.StartWithEndpointAsync(upstream.Origin);
        await using var cleanup = machine;
        Assert.Equal(ExitCodes.Success, (await machine.AskAsync()).ExitCode);
        var copy = machine.SharedFolder();

        await machine.RequireRootAsync("cp", "-R", Host.Data, ServiceMachine.AllowedUsers, Host.ServiceFile, copy);
        await machine.RequireRootAsync("chmod", "-R", "a+rX", copy);

        Assert.Contains(LeakScan.FilesBelow(copy), file => file.EndsWith("/vault.age", StringComparison.Ordinal));
        Assert.Empty(LeakScan.FilesWith(copy, key));
        Assert.False(key.IsIn(await machine.LogAsync()), "The log holds the key");
        Assert.False(key.IsIn(machine.Printed), "A command showed the key");
        string[] readable = await Host.CanEncryptAsync(machine) ? [] : ["identity.key"];
        Assert.Equal(
            readable,
            LeakScan.FilesBelow(copy)
                .Where(file => File.ReadAllText(file).Contains("AGE-SECRET-KEY-", StringComparison.Ordinal)).Select(Path.GetFileName));
    }

    private static async Task<string> IdentityFileAsync(ServiceMachine machine) =>
        await Host.CanEncryptAsync(machine) ? "identity.cred" : "identity.key";
}
