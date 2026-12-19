using System.Runtime.Versioning;
using Tdkd.E2E.Tests.Support;
using Tdkd.TestSupport.Windows;

namespace Tdkd.E2E.Tests.WindowsService;

/// <summary>Prints what Windows says about the installed service.</summary>
[Collection(ServiceTests.Name)]
[SupportedOSPlatform("windows")]
public class ServiceFactsProbeTests(ITestOutputHelper output)
{
    [Fact]
    public async Task Show()
    {
        await using var upstream = await SystemOne.StartAsync();
        var (machine, key) = await ServiceMachine.StartWithEndpointAsync(upstream.Origin);
        await using var cleanup = machine;
        await machine.RequireAnswerAsync();
        output.WriteLine(await ServiceMachine.DescribeAsync());
        foreach (var command in new[] { "qprivs", "qsidtype", "qfailureflag", "qdescription", "sdshow" })
        {
            output.WriteLine((await ServiceMachine.RunAsync("sc.exe", command, ServiceMachine.Service)).StandardOutput);
        }

        var process = await ServiceMachine.ProcessIdAsync();
        output.WriteLine(string.Join("\n", ProcessProbe.IdentityOf(process).Privileges));
        foreach (var user in new[] { machine.Agent, machine.Administrator })
        {
            var access = await machine.ProbeAsync(user, process, key);
            output.WriteLine($"{access.User} process=[{string.Join(",", access.ProcessRights)}] threads={access.Threads} "
                + $"[{string.Join(",", access.ThreadRights)}] token=[{string.Join(",", access.TokenRights)}] {access.Memory}");
            output.WriteLine((await machine.RunAsAsync(user, "", ServiceMachine.Client, "status")).StandardOutput);
            output.WriteLine((await machine.RunAsAsync(user, "", ServiceMachine.Broker, "service", "status")).StandardOutput);
            output.WriteLine((await machine.RunAsAsync(user, "", "whoami.exe", "/groups")).StandardOutput);
        }

        output.WriteLine((await ServiceMachine.RunAsync("reg.exe", "query",
            @"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList", "/s", "/v", "ProfileImagePath")).StandardOutput);
    }
}
