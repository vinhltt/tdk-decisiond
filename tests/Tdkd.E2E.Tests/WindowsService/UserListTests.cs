using System.Runtime.Versioning;
using System.Security.AccessControl;
using Tdkd.Contracts;
using Tdkd.E2E.Tests.Support;

namespace Tdkd.E2E.Tests.WindowsService;

/// <summary>A list of users that cannot be read is not a list without an entry.</summary>
[Collection(ServiceTests.Name)]
[SupportedOSPlatform("windows")]
public sealed class UserListTests
{
    private static readonly string List = Path.Combine(ServiceMachine.Settings, "allowed-users");

    /// <summary>Neither the user who asks nor the service can read it, as after a change by hand or by another program.</summary>
    [Fact]
    public async Task A_list_that_is_closed_is_not_taken_for_an_empty_one()
    {
        await using var upstream = await SystemOne.StartAsync();
        var (machine, _) = await ServiceMachine.StartWithEndpointAsync(upstream.Origin);
        await using var cleanup = machine;
        var onlyAdministrators = new FileSecurity();
        onlyAdministrators.SetSecurityDescriptorSddlForm("D:PAI(A;;FA;;;SY)(A;;FA;;;BA)", AccessControlSections.Access);
        new FileInfo(List).SetAccessControl(onlyAdministrators);

        var shown = await machine.RunAsAgentAsync(ServiceMachine.Broker, "service", "status");
        var ofAdministrator = await machine.RequireBrokerAsync(["service", "status"]);

        var text = $"{shown.ExitCode}\n{shown.StandardOutput}{shown.StandardError}";
        Assert.True(shown.ExitCode == ExitCodes.Success, text);
        Assert.Matches(@"Running:\s+yes", shown.StandardOutput);
        Assert.Matches(@"Users:\s+not known", shown.StandardOutput);
        Assert.Contains($"'{List}' is denied", shown.StandardOutput);
        Assert.Contains($"& \"{ServiceMachine.Broker}\" service status", shown.StandardOutput);
        Assert.Contains($@"\{machine.Agent.Name}", ofAdministrator.Screen.ReplaceLineEndings(""));
        Assert.DoesNotContain("not known", ofAdministrator.Screen);

        // The service reads the list when it starts. How the command that starts it ends depends on when the service gives up.
        await ServiceMachine.RequireAsync("net.exe", "stop", ServiceMachine.Service);
        await ServiceMachine.RunAsync("net.exe", "start", ServiceMachine.Service);
        await machine.WaitUntilAsync(
            async () => (await ServiceMachine.MessagesAsync()).Contains($"{List} does not say who may use the service", StringComparison.Ordinal),
            "A message about the list");
        Assert.Equal(ExitCodes.BrokerLocked, (await machine.AskAsync()).ExitCode);
        Assert.Empty(upstream.Requests);

        // The next installation opens the list again and keeps who is on it.
        await machine.RequireBrokerAsync(["service", "install"]);
        await machine.RequireAnswerAsync();
    }

    /// <summary>It looks like an account of Windows, which allows 15 numbers after the authority and not 16.</summary>
    [Fact]
    public async Task A_list_with_an_account_that_Windows_does_not_know_is_called_damaged()
    {
        await using var machine = await ServiceMachine.StartAsync();
        await machine.RequireBrokerAsync(["service", "install", "--user", machine.Agent.Name]);
        await File.WriteAllTextAsync(
            List, $"S-1-5-{string.Join('-', Enumerable.Range(1, 16))} # sample\n", TestContext.Current.CancellationToken);

        var shown = await machine.RunAsAgentAsync(ServiceMachine.Broker, "service", "status");

        Assert.True(shown.ExitCode == ExitCodes.Success, $"{shown.ExitCode}\n{shown.StandardOutput}{shown.StandardError}");
        Assert.Matches(@"Users:\s+not known", shown.StandardOutput);
        Assert.Contains($"{List} is damaged", shown.StandardOutput);
    }
}
