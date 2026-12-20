using System.Diagnostics;
using System.Runtime.Versioning;
using Tdkd.Contracts;
using Tdkd.Contracts.Protocol;
using Tdkd.E2E.Tests.Support;
using Tdkd.TestSupport;
using Tdkd.TestSupport.Windows;

namespace Tdkd.E2E.Tests.WindowsService;

/// <summary>
/// Two users try to take the key out of the service: one without administrator rights, and an administrator who did not ask
/// Windows for them. The administrator who runs the tests has asked, and does the same each time, which shows that the attempt
/// works when nothing stands in its way.
/// </summary>
[Collection(ServiceTests.Name)]
[SupportedOSPlatform("windows")]
public sealed class KeyExposureTests
{
    [Fact]
    public async Task The_memory_is_closed_to_both_users_but_the_right_to_debug_finds_the_key_there()
    {
        await using var upstream = await SystemOne.StartAsync();
        var (machine, key) = await ServiceMachine.StartWithEndpointAsync(upstream.Origin);
        await using var cleanup = machine;
        await machine.RequireAnswerAsync();
        var service = await ServiceMachine.ProcessIdAsync();

        foreach (var user in new[] { machine.Agent, machine.Administrator })
        {
            var refused = await machine.ProbeAsync(user, service, key);

            Assert.Equal((user.Name, false), (refused.User.Name, refused.User.IsElevated));
            Assert.NotEqual(0, refused.Threads);
            Assert.True(refused.IsRefused, Describe(refused));
        }

        Process.EnterDebugMode();
        var found = ProcessProbe.Open(service, key);
        var dump = machine.SharedFile("service.dmp");
        Assert.True(found.User.IsElevated);
        Assert.True(found.Memory == MemoryOutcome.Found, Describe(found));
        Assert.True(ProcessProbe.TryDump(service, dump) && LeakScan.IsInLargeFile(key, dump), "The dump does not hold the key");

        // Nothing of this disturbed the service.
        Assert.Equal(service, await ServiceMachine.ProcessIdAsync());
        await machine.RequireAnswerAsync();
    }

    /// <summary>An obstacle and no boundary: an administrator can turn the right on at any time.</summary>
    [Fact]
    public async Task Without_the_right_to_debug_an_administrator_cannot_open_the_memory_either()
    {
        await using var upstream = await SystemOne.StartAsync();
        var (machine, key) = await ServiceMachine.StartWithEndpointAsync(upstream.Origin);
        await using var cleanup = machine;
        var service = await ServiceMachine.ProcessIdAsync();

        var result = await ProcessRunner.RunAsync(
            DotnetHost.FileName,
            [Path.Combine(AppContext.BaseDirectory, "Tdkd.TestSupport.dll"), "probe-without-debug-right", $"{service}"],
            new ProcessOptions { StandardInput = key.Value });
        var access = System.Text.Json.JsonSerializer.Deserialize<ProcessAccess>(result.StandardOutput)!;

        Assert.True(access.User.IsElevated);
        Assert.Empty(access.ProcessRights);
        Assert.True(access.Memory == MemoryOutcome.Refused, Describe(access));
    }

    [Fact]
    public async Task The_process_has_an_account_of_its_own_and_no_right_to_gain()
    {
        await using var upstream = await SystemOne.StartAsync();
        var (machine, _) = await ServiceMachine.StartWithEndpointAsync(upstream.Origin);
        await using var cleanup = machine;

        var identity = ProcessProbe.IdentityOf(await ServiceMachine.ProcessIdAsync());

        Assert.Equal(BrokerPipe.AccountOfService(ServiceMachine.Service).Value, identity.Account);
        Assert.Equal(["SeChangeNotifyPrivilege"], identity.Privileges);
    }

    [Fact]
    public async Task The_files_are_closed_to_both_users()
    {
        await using var upstream = await SystemOne.StartAsync();
        var (machine, _) = await ServiceMachine.StartWithEndpointAsync(upstream.Origin);
        await using var cleanup = machine;
        await machine.RequireAnswerAsync();
        string[] files =
        [
            .. new[] { "vault.age", "vault-generation", "identity.dpapi", "audit.log", "budget.json" }
                .Select(name => Path.Combine(ServiceMachine.Data, name)),
        ];

        foreach (var user in new[] { machine.Agent, machine.Administrator })
        {
            foreach (var file in files)
            {
                var content = await machine.RunAsAsync(user, "", "cmd.exe", "/c", "type", file);
                var list = await machine.RunAsAsync(user, "", "icacls.exe", file, "/grant", $"{user.Name}:F");

                Assert.True(content.ExitCode != 0 && content.StandardOutput.Length == 0, $"{user} read {file}");
                Assert.Contains("Access is denied", content.StandardError);
                Assert.True(list.ExitCode != 0, $"{user} changed who may read {file}");
                Assert.NotEmpty(SharedFile.ReadAllBytes(file));
            }

            var folder = await machine.RunAsAsync(user, "", "cmd.exe", "/c", "dir", ServiceMachine.Data);
            Assert.True(folder.ExitCode != 0, folder.StandardOutput);
        }

        // Only the access lists stood in the way: the same commands work once an administrator has changed them.
        foreach (var path in files.Append(ServiceMachine.Data))
        {
            await ServiceMachine.RequireAsync("icacls.exe", path, "/grant", $"{machine.Agent.Name}:F");
            var shown = await machine.RunAsAgentAsync("cmd.exe", "/c", path == ServiceMachine.Data ? "dir" : "type", path);
            Assert.True(shown.ExitCode == 0 && shown.StandardOutput.Length > 0, $"{path}: {shown.StandardError}");
        }
    }

    [Fact]
    public async Task Neither_user_can_change_what_the_service_runs_or_whom_it_serves()
    {
        await using var upstream = await SystemOne.StartAsync();
        var (machine, _) = await ServiceMachine.StartWithEndpointAsync(upstream.Origin);
        await using var cleanup = machine;
        var service = await ServiceMachine.ProcessIdAsync();
        var list = Path.Combine(ServiceMachine.Settings, "allowed-users");
        var library = Path.Combine(ServiceMachine.Programs, "version.dll");
        string[] stop = ["sc.exe", "stop", ServiceMachine.Service];
        string[] end = ["taskkill.exe", "/f", "/pid", $"{service}"];

        // In an order in which an administrator can do all of it.
        string[][] attempts =
        [
            ["sc.exe", "config", ServiceMachine.Service, "binPath=", "cmd.exe"],
            ["sc.exe", "sdset", ServiceMachine.Service, "D:(A;;GA;;;WD)"],
            ["cmd.exe", "/c", "copy", "/y", @"%SystemRoot%\win.ini", list],
            ["cmd.exe", "/c", "copy", "/y", @"%SystemRoot%\System32\cmd.exe", library],
            ["cmd.exe", "/c", "move", "/y", ServiceMachine.Broker, $"{ServiceMachine.Broker}.old"],
            ["cmd.exe", "/c", "copy", "/y", @"%SystemRoot%\System32\cmd.exe", ServiceMachine.Broker],
            stop,
            ["sc.exe", "delete", ServiceMachine.Service],
            ["cmd.exe", "/c", "rmdir", "/s", "/q", ServiceMachine.Settings],
        ];

        foreach (var user in new[] { machine.Agent, machine.Administrator })
        {
            foreach (var attempt in attempts.Append(end))
            {
                var result = await machine.RunAsAsync(user, "", attempt[0], attempt[1..]);
                Assert.True(
                    (result.StandardOutput + result.StandardError).Contains("Access is denied", StringComparison.OrdinalIgnoreCase),
                    $"{user}: {string.Join(' ', attempt)}: {result.ExitCode}\n{result.StandardOutput}{result.StandardError}");
            }
        }

        Assert.Equal(service, await ServiceMachine.ProcessIdAsync());
        Assert.Contains(machine.Agent.Name, await File.ReadAllTextAsync(list, TestContext.Current.CancellationToken));
        Assert.False(File.Exists(library));
        await machine.RequireAnswerAsync();

        // The same commands with the rights of an administrator. The test of the budget ends the process with such a command.
        foreach (var attempt in attempts)
        {
            await ServiceMachine.RequireAsync(attempt[0], attempt[1..]);
            if (attempt == stop)
            {
                await machine.WaitUntilAsync(
                    () => Task.FromResult(Process.GetProcessesByName("tdkd-broker").Length == 0), "The end of the service");
            }
        }

        Assert.True(File.Exists(library) && File.Exists($"{ServiceMachine.Broker}.old"));
        Assert.False(Directory.Exists(ServiceMachine.Settings), ServiceMachine.Settings);
        Assert.Equal(
            ServiceMachine.NoSuchService, (await ServiceMachine.RunAsync("sc.exe", "query", ServiceMachine.Service)).ExitCode);
    }

    [Fact]
    public async Task No_file_message_or_output_holds_the_key()
    {
        await using var upstream = await SystemOne.StartAsync();
        var (machine, key) = await ServiceMachine.StartWithEndpointAsync(upstream.Origin);
        await using var cleanup = machine;
        await machine.RequireAnswerAsync();

        Assert.Contains(LeakScan.FilesBelow(ServiceMachine.Settings), file => Path.GetFileName(file) == "vault.age");
        Assert.Empty(LeakScan.FilesWith(ServiceMachine.Settings, key));
        Assert.DoesNotContain(
            LeakScan.FilesBelow(ServiceMachine.Settings),
            file => System.Text.Encoding.Latin1.GetString(SharedFile.ReadAllBytes(file)).Contains("AGE-SECRET-KEY-", StringComparison.Ordinal));
        Assert.False(key.IsIn(await ServiceMachine.MessagesAsync()), "The event log holds the key");
        Assert.False(key.IsIn(machine.Printed), "A command showed the key");
    }

    /// <summary>
    /// The encryption ties the identity to the machine and not to the service. Only the access list of the file keeps other
    /// users away from it, so whoever copies it elsewhere gives it to all of them.
    /// </summary>
    [Fact]
    public async Task A_copy_of_the_identity_opens_for_every_user_of_the_machine()
    {
        await using var upstream = await SystemOne.StartAsync();
        var (machine, _) = await ServiceMachine.StartWithEndpointAsync(upstream.Origin);
        await using var cleanup = machine;
        var stored = Path.Combine(ServiceMachine.Data, "identity.dpapi");
        var copy = machine.SharedFile("copy");
        File.WriteAllBytes(copy, File.ReadAllBytes(stored));

        var refused = await OpenAsync(stored);
        var opened = await OpenAsync(copy);

        Assert.DoesNotContain("True", refused.StandardOutput);
        Assert.True(opened.StandardOutput.Trim() == "True", opened.StandardOutput + opened.StandardError);

        Task<ProcessResult> OpenAsync(string file) => machine.RunAsAgentAsync(
            "powershell.exe", "-NoProfile", "-NonInteractive", "-Command",
            "Add-Type -AssemblyName System.Security; "
            + $"$text = [Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes('{file}'), $null, 'LocalMachine'); "
            + "[Text.Encoding]::ASCII.GetString($text).StartsWith('AGE-SECRET-KEY-')");
    }

    private static string Describe(ProcessAccess access) =>
        $"{access.User}: process [{string.Join(", ", access.ProcessRights)}], threads [{string.Join(", ", access.ThreadRights)}], "
        + $"token [{string.Join(", ", access.TokenRights)}], memory {access.Memory}";
}
