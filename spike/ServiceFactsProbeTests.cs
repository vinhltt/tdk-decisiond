using System.Diagnostics;
using System.Runtime.Versioning;
using Tdkd.E2E.Tests.Support;
using Tdkd.TestSupport;
using Tdkd.TestSupport.Windows;

namespace Tdkd.E2E.Tests.WindowsService;

/// <summary>Writes what Windows says about the installed service into files, because a passed test shows no output.</summary>
[Collection(ServiceTests.Name)]
[SupportedOSPlatform("windows")]
public class ServiceFactsProbeTests
{
    private readonly List<string> _lines = [];
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    private void Note(string text) => _lines.Add($"[{_clock.Elapsed.TotalSeconds:F1}s] {text}");

    private void Save(string name) => File.WriteAllLines(Path.Combine(Environment.GetEnvironmentVariable("RUNNER_TEMP")!, name), _lines);

    [Fact]
    public async Task Show()
    {
        await using var upstream = await SystemOne.StartAsync();
        await using var machine = await ServiceMachine.StartAsync();
        Note("programs copied");
        Note((await machine.RunBrokerAsync(["service", "install", "--user", machine.Agent.Name])).Screen);
        Note((await machine.RunAsAgentAsync(ServiceMachine.Broker, "service", "status")).StandardOutput);
        Note((await machine.ProvisionAsync(SentinelKey.Create())).Screen);
        Note((await machine.RunAsAgentAsync(ServiceMachine.Broker, "service", "status")).StandardOutput);
        var key = await machine.SetUpAsync(upstream.Origin);
        Note("set up");
        await machine.RequireAnswerAsync();
        Note("answered");
        foreach (var command in new string[][]
        {
            ["sc.exe", "qc", ServiceMachine.Service], ["sc.exe", "qfailure", ServiceMachine.Service],
            ["sc.exe", "qfailureflag", ServiceMachine.Service], ["sc.exe", "qprivs", ServiceMachine.Service],
            ["sc.exe", "qsidtype", ServiceMachine.Service], ["sc.exe", "sdshow", ServiceMachine.Service],
            ["icacls.exe", ServiceMachine.Settings], ["icacls.exe", ServiceMachine.Data],
            ["icacls.exe", Path.Combine(ServiceMachine.Data, "vault.age")], ["icacls.exe", Path.Combine(ServiceMachine.Data, "identity.dpapi")],
            ["icacls.exe", Path.Combine(ServiceMachine.Data, "audit.log")],
        })
        {
            Note(string.Join(' ', command) + "\n" + (await ServiceMachine.RunAsync(command[0], command[1..])).StandardOutput);
        }

        var process = await ServiceMachine.ProcessIdAsync();
        Note(string.Join(", ", ProcessProbe.IdentityOf(process).Privileges));
        foreach (var user in new[] { machine.Agent, machine.Administrator })
        {
            var access = await machine.ProbeAsync(user, process, key);
            Note($"{access.User} process=[{string.Join(",", access.ProcessRights)}] threads={access.Threads} "
                + $"[{string.Join(",", access.ThreadRights)}] token=[{string.Join(",", access.TokenRights)}] {access.Memory}");
            Note((await machine.RunAsAsync(user, "", ServiceMachine.Client, "status")).StandardOutput);
            Note((await machine.RunAsAsync(user, "", "whoami.exe", "/groups")).StandardOutput);
        }

        Note((await machine.RunBrokerAsync(["service", "uninstall"], Tdkd.TestSupport.Pty.PtyStep.TypeText("[y/N] ", "y\n"))).Screen);
        Save("facts.txt");
    }

    /// <summary>Does the attempt of the service itself make Windows download a missing authority?</summary>
    [Fact]
    public async Task Authority()
    {
        const string count =
            "'roots: ' + @(Get-ChildItem Cert:\\LocalMachine\\Root, Cert:\\LocalMachine\\AuthRoot | Where-Object Subject -match 'GTS Root|GlobalSign').Count";
        const string remove =
            "Remove-ItemProperty HKLM:\\SOFTWARE\\Policies\\Microsoft\\SystemCertificates\\AuthRoot DisableRootAutoUpdate -ErrorAction SilentlyContinue;"
            + "Get-ChildItem Cert:\\LocalMachine\\Root, Cert:\\LocalMachine\\AuthRoot | Where-Object Subject -match 'GTS Root|GlobalSign' | Remove-Item -ErrorAction SilentlyContinue; "
            + count;
        Note(await PowerShellAsync(remove));
        var (machine, _) = await ServiceMachine.StartWithEndpointAsync("https://www.google.com");
        await using var cleanup = machine;
        Note("installed: " + await PowerShellAsync(count));
        var first = await machine.AskAsync();
        Note($"asked: {first.ExitCode} {first.StandardError}");
        Note(await PowerShellAsync(count));
        Note(await PowerShellAsync("Restart-Service tdkd-broker; (Get-Service tdkd-broker).Status"));
        var second = await machine.AskAsync();
        Note($"asked after the restart: {second.ExitCode} {second.StandardError}");
        Save("authority.txt");
    }

    private static async Task<string> PowerShellAsync(string script)
    {
        var result = await ServiceMachine.RunAsync("powershell", "-NoProfile", "-Command", script);
        return $"[{result.ExitCode}] {result.StandardOutput.Trim()} {result.StandardError.Trim()}";
    }
}
