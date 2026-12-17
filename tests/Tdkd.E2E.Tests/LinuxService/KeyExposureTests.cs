using System.Globalization;
using Tdkd.Contracts;
using Tdkd.E2E.Tests.Support;
using Tdkd.TestSupport;

namespace Tdkd.E2E.Tests.LinuxService;

/// <summary>
/// An agent without administrator rights tries to take the key out of the service. Root does the same each time, which
/// shows that the attempt works when nothing stands in its way.
/// </summary>
[Collection(ServiceTests.Name)]
public class KeyExposureTests
{
    [Fact]
    public async Task The_files_and_the_process_are_closed_to_the_agent()
    {
        await using var upstream = await SystemOne.StartAsync();
        var (machine, _) = await ServiceMachine.StartWithEndpointAsync(upstream.Origin);
        await using var cleanup = machine;
        var process = await machine.ProcessIdAsync();
        string[] identity = await machine.CanEncryptAsync()
            ? [$"{ServiceMachine.Data}/identity.cred", ServiceMachine.Credential]
            : [$"{ServiceMachine.Data}/identity.key"];
        string[] targets =
        [
            $"{ServiceMachine.Data}/vault.age", $"{ServiceMachine.Data}/audit.log", $"{ServiceMachine.Data}/budget.json",
            $"/proc/{process}/environ", $"/proc/{process}/maps", .. identity,
        ];

        foreach (var target in targets)
        {
            var agent = await machine.RunAsAgentAsync("head", "--bytes=1", target);
            var root = await machine.RunAsRootAsync("head", "--bytes=1", target);

            Assert.True(agent.ExitCode != 0 && agent.StandardOutput.Length == 0, $"The agent read {target}");
            Assert.Contains("Permission denied", agent.StandardError);
            Assert.True(root.ExitCode == 0 && root.StandardOutput.Length > 0, $"{target}: {root.StandardError}");
        }
    }

    [Fact]
    public async Task The_agent_cannot_read_the_memory_but_root_finds_the_key_there()
    {
        await using var upstream = await SystemOne.StartAsync();
        var (machine, key) = await ServiceMachine.StartWithEndpointAsync(upstream.Origin);
        await using var cleanup = machine;
        Assert.Equal(ExitCodes.Success, (await machine.AskAsync()).ExitCode);
        var process = await machine.ProcessIdAsync();
        var folder = machine.SharedFolder();

        var memory = await machine.RunAsAgentAsync("dd", $"if=/proc/{process}/mem", "of=/dev/null", "count=1");
        var agent = await machine.RunAsAgentAsync(DumpCommand(process, $"{folder}/agent"));
        var root = await machine.RunAsRootAsync(DumpCommand(process, $"{folder}/root"));

        Assert.NotEqual(0, memory.ExitCode);
        Assert.Contains("Permission denied", memory.StandardError);
        Assert.False(File.Exists($"{folder}/agent"), "The agent dumped the memory");
        Assert.Matches("Could not attach|not permitted", agent.StandardOutput + agent.StandardError);
        Assert.True(await machine.ExistsAsync($"{folder}/root"), root.StandardOutput + root.StandardError);
        await machine.RequireRootAsync("chmod", "a+r", $"{folder}/root");
        Assert.True(LeakScan.IsInLargeFile(key, $"{folder}/root"), "The dump does not hold the key");
    }

    [Fact]
    public async Task Neither_the_files_nor_the_journal_hold_the_key()
    {
        await using var upstream = await SystemOne.StartAsync();
        var (machine, key) = await ServiceMachine.StartWithEndpointAsync(upstream.Origin);
        await using var cleanup = machine;
        Assert.Equal(ExitCodes.Success, (await machine.AskAsync()).ExitCode);
        var copy = machine.SharedFolder();

        await machine.RequireRootAsync(
            "cp", "--recursive", ServiceMachine.Data, ServiceMachine.Settings, ServiceMachine.UnitFile, copy);
        await machine.RequireRootAsync("chmod", "--recursive", "a+rX", copy);

        Assert.Contains(LeakScan.FilesBelow(copy), file => file.EndsWith("/vault.age", StringComparison.Ordinal));
        Assert.Empty(LeakScan.FilesWith(copy, key));
        Assert.False(key.IsIn(await machine.JournalAsync()), "The journal holds the key");
        Assert.False(key.IsIn(machine.Printed), "A command showed the key");
        string[] readable = await machine.CanEncryptAsync() ? [] : ["identity.key"];
        Assert.Equal(
            readable,
            LeakScan.FilesBelow(copy)
                .Where(file => File.ReadAllText(file).Contains("AGE-SECRET-KEY-", StringComparison.Ordinal)).Select(Path.GetFileName));
    }

    [Fact]
    public async Task The_process_runs_under_its_own_account_without_any_right_to_gain()
    {
        await using var upstream = await SystemOne.StartAsync();
        var (machine, _) = await ServiceMachine.StartWithEndpointAsync(upstream.Origin);
        await using var cleanup = machine;
        var process = await machine.ProcessIdAsync();

        var account = (await machine.RequireRootAsync("id", "--user", ServiceMachine.Account)).Trim();
        var status = File.ReadLines($"/proc/{process}/status")
            .Select(line => line.Split(':', 2)).ToDictionary(parts => parts[0], parts => parts[1].Trim());
        var variables = (await machine.RequireRootAsync("cat", $"/proc/{process}/environ"))
            .Split('\0', StringSplitOptions.RemoveEmptyEntries).Select(variable => variable.Split('=')[0]).ToList();

        Assert.All(status["Uid"].Split('\t'), id => Assert.Equal(account, id));
        Assert.Equal(("1", "2"), (status["NoNewPrivs"], status["Seccomp"]));
        Assert.All(
            ["CapInh", "CapPrm", "CapEff", "CapBnd", "CapAmb"],
            set => Assert.Equal(0UL, ulong.Parse(status[set], NumberStyles.HexNumber, CultureInfo.InvariantCulture)));

        // systemd says where it listens. Its other variables mean nothing to the program, which drops them.
        Assert.Contains("NOTIFY_SOCKET", variables);
        Assert.DoesNotContain(variables, name =>
            name is "HOME" or "USER" or "LOGNAME" or "LANG" or "LC_ALL" or "TERM" or "TZ" or "SUDO_UID"
                || name.StartsWith("XDG_", StringComparison.Ordinal));
        Assert.Contains(
            await machine.CanEncryptAsync() ? "encrypted with a key of this machine" : "in a file that only the service can read",
            (await machine.RunAsAgentAsync(ServiceMachine.Broker, "service", "status")).StandardOutput);
    }

    [Fact]
    public async Task A_machine_that_cannot_encrypt_keeps_the_identity_in_a_file_of_the_service()
    {
        await using var upstream = await SystemOne.StartAsync();
        await using var machine = await ServiceMachine.StartAsync();
        const string identity = $"{ServiceMachine.Data}/identity.key";
        var tool = Requirements.Program("systemd-creds");
        await machine.RequireRootAsync("mv", tool, $"{tool}.away");
        try
        {
            await machine.SetUpAsync(upstream.Origin);
        }
        finally
        {
            await machine.RequireRootAsync("mv", $"{tool}.away", tool);
        }

        var status = await machine.RunAsAgentAsync(ServiceMachine.Broker, "service", "status");
        var agent = await machine.RunAsAgentAsync("cat", identity);

        Assert.Contains("cannot encrypt", machine.Printed.ReplaceLineEndings(" "));
        Assert.Contains("in a file that only the service can read", status.StandardOutput);
        Assert.Equal(
            $"{ServiceMachine.Account}:{ServiceMachine.Account} 600 {identity}",
            Assert.Single(await machine.FilesBelowAsync(identity)));
        Assert.Contains("Permission denied", agent.StandardError);
        Assert.Equal(ExitCodes.Success, (await machine.AskAsync()).ExitCode);
    }

    private static string[] DumpCommand(int process, string file) =>
        ["gdb", "-nx", "-batch", "-p", $"{process}", "-ex", $"generate-core-file {file}"];
}
