using System.Diagnostics;
using System.Globalization;
using Tdkd.Contracts;
using Tdkd.E2E.Tests.MacOS;
using Tdkd.TestSupport;

namespace Tdkd.E2E.Tests.Service;

/// <summary>
/// Where a system keeps the service and how an administrator looks at it and handles it, without the program under test.
/// </summary>
internal abstract class ServiceHost
{
    public const string Account = "_tdkd";

    /// <summary>Where the programs for the whole system are.</summary>
    public abstract string Programs { get; }

    /// <summary>What tells the service manager about the service.</summary>
    public abstract string ServiceFile { get; }

    public abstract string Settings { get; }

    public abstract string Data { get; }

    public abstract string Runtime { get; }

    /// <summary>Owner and group of a file that an administrator's command writes for everybody.</summary>
    public abstract string OwnerOfSettings { get; }

    /// <summary>Owner and group of a vault that stays when the service goes.</summary>
    public abstract string OwnerOfKeptVault { get; }

    /// <summary>How the program writes a command for an administrator.</summary>
    public abstract string AdministratorCommand(string command);

    /// <summary>What a user would type to stop the service.</summary>
    public abstract string[] StopCommand { get; }

    /// <summary>What the client tells the user to type when the service does not answer.</summary>
    public abstract string RestartCommand { get; }

    /// <summary>Files with secrets that the system itself makes for the service.</summary>
    public abstract IReadOnlyList<string> SystemFilesWithSecrets(int process);

    /// <summary>
    /// Says whether this machine can encrypt the identity, without asking the program under test. Where it can, the service has
    /// to keep it encrypted.
    /// </summary>
    public abstract Task<bool> CanEncryptAsync(ServiceMachine machine);

    /// <returns>Zero when the service does not serve.</returns>
    public abstract Task<int> ProcessIdAsync(ServiceMachine machine);

    /// <returns>False when the service does not serve afterwards.</returns>
    public abstract Task<bool> RestartAsync(ServiceMachine machine);

    /// <summary>
    /// Ends the process in the middle of its work, as the least of all users who can. The system starts the service again.
    /// </summary>
    public abstract Task<ProcessResult> InterruptAsync(ServiceMachine machine);

    /// <summary>What the service printed.</summary>
    public abstract Task<string> LogAsync(ServiceMachine machine);

    /// <summary>More about the state of the service, for the message of a test that failed.</summary>
    public abstract Task<string> DescribeAsync(ServiceMachine machine);

    /// <summary>Owner, group, mode and path of a file or folder and of everything below it.</summary>
    public abstract Task<IReadOnlyList<string>> FilesBelowAsync(ServiceMachine machine, string path);

    /// <summary>The numbers of the further groups whose files a process may open, with any of its threads.</summary>
    public abstract Task<IReadOnlyList<uint>> GroupsOfAsync(ServiceMachine machine, int process);

    public abstract Task<uint> AccountGroupAsync(ServiceMachine machine);

    public abstract Task<bool> HasAccountAsync(ServiceMachine machine);

    /// <summary>False as well when only a part of it is left.</summary>
    public abstract Task<bool> IsKnownToTheServiceManagerAsync(ServiceMachine machine);

    /// <summary>Shell commands that remove every trace of the service. They succeed when there is none.</summary>
    public abstract string RemovalScript { get; }

    protected static int Number(string text) => int.Parse(text, CultureInfo.InvariantCulture);

    protected static IReadOnlyList<string> Lines(string text) => text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
}

/// <summary>Linux with systemd.</summary>
internal sealed class SystemdHost : ServiceHost
{
    private const string Unit = "tdkd-broker.service";

    /// <summary>Where systemd puts the decrypted identity.</summary>
    private const string Credential = $"/run/credentials/{Unit}/identity";

    public override string Programs => "/usr/local/bin";

    public override string ServiceFile => $"/etc/systemd/system/{Unit}";

    public override string Settings => "/etc/tdkd";

    public override string Data => "/var/lib/tdkd";

    public override string Runtime => "/run/tdkd";

    public override string OwnerOfSettings => "root:root";

    public override string OwnerOfKeptVault => "root:root";

    public override string[] StopCommand => ["systemctl", "--no-ask-password", "stop", Unit];

    public override string RestartCommand => "sudo systemctl restart tdkd-broker";

    public override string RemovalScript => $"""
        systemctl disable --now {Unit} 2>/dev/null
        rm -rf {ServiceFile} {ServiceFile}.d {Settings} {Data} {Runtime}
        systemctl daemon-reload
        systemctl reset-failed {Unit} 2>/dev/null
        ! id {Account} >/dev/null 2>&1 || userdel {Account}
        """;

    public override string AdministratorCommand(string command) => $"sudo tdkd-broker {command}";

    public override IReadOnlyList<string> SystemFilesWithSecrets(int process) =>
        [$"/proc/{process}/environ", $"/proc/{process}/maps", .. File.Exists($"{Data}/identity.key") ? [] : new[] { Credential }];

    public override async Task<bool> CanEncryptAsync(ServiceMachine machine) =>
        (await machine.RunAsRootAsync(
            "sh", "-c", "echo sample | systemd-creds encrypt --name=sample - - | systemd-creds decrypt --name=sample - -"))
            .StandardOutput.Trim() == "sample";

    public override async Task<int> ProcessIdAsync(ServiceMachine machine) =>
        Number(await machine.RequireRootAsync("systemctl", "show", Unit, "--property=MainPID", "--value"));

    public override async Task<bool> RestartAsync(ServiceMachine machine) =>
        (await machine.RunAsRootAsync("systemctl", "restart", Unit)).ExitCode == ExitCodes.Success;

    /// <summary>
    /// Only the main process, and the service has no other. For all of them, systemd 255 also goes through the threads, and it
    /// reports an error when it meets one that is still ending.
    /// </summary>
    public override Task<ProcessResult> InterruptAsync(ServiceMachine machine) =>
        machine.RunAsRootAsync("systemctl", "kill", "--kill-whom=main", "--signal=KILL", Unit);

    public override async Task<string> LogAsync(ServiceMachine machine) =>
        (await machine.RunAsRootAsync("journalctl", "--unit", Unit, "--no-pager", "--output=cat")).StandardOutput;

    public override async Task<string> DescribeAsync(ServiceMachine machine) =>
        (await machine.RunAsRootAsync("systemctl", "status", "--no-pager", Unit)).StandardOutput;

    public override async Task<IReadOnlyList<string>> FilesBelowAsync(ServiceMachine machine, string path) =>
        Lines(await machine.RequireRootAsync("find", path, "-printf", "%u:%g %m %p\\n"));

    public override async Task<IReadOnlyList<uint>> GroupsOfAsync(ServiceMachine machine, int process) =>
        [
            .. (await machine.RequireRootAsync("sh", "-c", $"cat /proc/{process}/task/*/status"))
                .Split('\n').Where(line => line.StartsWith("Groups:", StringComparison.Ordinal))
                .SelectMany(line => line["Groups:".Length..].Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries))
                .Select(uint.Parse).Distinct().Order(),
        ];

    public override async Task<uint> AccountGroupAsync(ServiceMachine machine) =>
        uint.Parse(await machine.RequireRootAsync("id", "-g", Account), CultureInfo.InvariantCulture);

    public override async Task<bool> HasAccountAsync(ServiceMachine machine) =>
        (await machine.RunAsRootAsync("getent", "passwd", Account)).ExitCode == 0
        || (await machine.RunAsRootAsync("getent", "group", Account)).ExitCode == 0;

    public override async Task<bool> IsKnownToTheServiceManagerAsync(ServiceMachine machine) =>
        (await machine.RunAsRootAsync("systemctl", "list-unit-files", "tdkd*", "--no-legend")).StandardOutput.Length > 0;
}

/// <summary>macOS.</summary>
internal sealed class LaunchdHost : ServiceHost
{
    private const string Job = "system/tdkd-broker";

    /// <summary>launchd starts the job only once in ten seconds, so a restart right after another one waits that long.</summary>
    private static readonly TimeSpan RestartLimit = TimeSpan.FromSeconds(25);

    /// <summary>The kernel tells the groups of a process only to a program, and no tool of the system prints them.</summary>
    private const string GroupReader = """
        #include <stdio.h>
        #include <stdlib.h>
        #include <sys/sysctl.h>

        int main(int argc, char **argv) {
          struct kinfo_proc process;
          size_t size = sizeof process;
          int name[] = {CTL_KERN, KERN_PROC, KERN_PROC_PID, argc == 2 ? atoi(argv[1]) : 0};
          if (sysctl(name, 4, &process, &size, NULL, 0) != 0 || size == 0) return 1;
          for (int index = 0; index < process.kp_eproc.e_ucred.cr_ngroups; index++)
            printf("%u\n", process.kp_eproc.e_ucred.cr_groups[index]);
          return 0;
        }
        """;

    public override string Programs => "/opt/tdkd/bin";

    public override string ServiceFile => "/Library/LaunchDaemons/tdkd-broker.plist";

    public override string Settings => "/Library/Application Support/tdkd";

    public override string Data => $"{Settings}/data";

    public override string Runtime => $"{Settings}/run";

    // A new file gets the group of its folder on macOS.
    public override string OwnerOfSettings => "root:admin";

    public override string OwnerOfKeptVault => "root:wheel";

    public override string[] StopCommand => ["launchctl", "bootout", Job];

    public override string RestartCommand => "sudo /opt/tdkd/bin/tdkd-broker service install";

    public override string RemovalScript => $"""
        launchctl bootout {Job} 2>/dev/null
        launchctl enable {Job}
        pkill -9 -U {Account} 2>/dev/null
        rm -rf '{ServiceFile}' '{Settings}' /opt/tdkd /etc/paths.d/tdkd
        for entry in /Groups/{Account} /Users/{Account}; do
          ! dscl . -read $entry >/dev/null 2>&1 || dscl . -delete $entry || exit 1
        done
        """;

    public override string AdministratorCommand(string command) => $"sudo {Programs}/tdkd-broker {command}";

    public override IReadOnlyList<string> SystemFilesWithSecrets(int process) => [];

    public override Task<bool> CanEncryptAsync(ServiceMachine machine) => Task.FromResult(false);

    public override async Task<int> ProcessIdAsync(ServiceMachine machine)
    {
        var serving = await machine.RunAsRootAsync("cat", $"{Runtime}/serving");
        var running = await machine.RunAsRootAsync("pgrep", "-U", Account);
        return serving.ExitCode == 0 && Lines(running.StandardOutput).Contains(serving.StandardOutput.Trim())
            ? Number(serving.StandardOutput)
            : 0;
    }

    public override async Task<bool> RestartAsync(ServiceMachine machine)
    {
        var before = await ProcessIdAsync(machine);
        await machine.RequireRootAsync("launchctl", "kickstart", "-k", Job);
        for (var waiting = Stopwatch.StartNew(); waiting.Elapsed < RestartLimit;)
        {
            if (await ProcessIdAsync(machine) is not 0 and var process && process != before)
            {
                return true;
            }

            await Task.Delay(200, TestContext.Current.CancellationToken);
        }

        return false;
    }

    /// <summary>launchd lets every user start a job of the system again, whatever it is doing.</summary>
    public override Task<ProcessResult> InterruptAsync(ServiceMachine machine) =>
        machine.RunAsAgentAsync("launchctl", "kickstart", "-k", Job);

    public override async Task<string> LogAsync(ServiceMachine machine) =>
        (await machine.RunAsRootAsync("cat", $"{Data}/service.log")).StandardOutput;

    public override async Task<string> DescribeAsync(ServiceMachine machine) =>
        (await machine.RunAsRootAsync(
            "sh", "-c", $"launchctl print {Job}; ps -axo user,ruser,pid,lstart,command | grep '[t]dkd-broker'; ls -laeR '{Settings}'"))
            .StandardOutput;

    public override async Task<IReadOnlyList<string>> FilesBelowAsync(ServiceMachine machine, string path) =>
        Lines(await machine.RequireRootAsync("find", path, "-exec", "/usr/bin/stat", "-f", "%Su:%Sg %Lp %N", "{}", "+"));

    public override async Task<IReadOnlyList<uint>> GroupsOfAsync(ServiceMachine machine, int process)
    {
        var program = $"{machine.SharedFolder()}/groups";
        await MacPrograms.CompileAsync(GroupReader, program);
        return [.. Lines(await machine.RequireRootAsync(program, $"{process}")).Select(uint.Parse).Distinct().Order()];
    }

    public override async Task<uint> AccountGroupAsync(ServiceMachine machine) =>
        uint.Parse(await machine.RequireRootAsync("id", "-g", Account), CultureInfo.InvariantCulture);

    public override async Task<bool> HasAccountAsync(ServiceMachine machine) =>
        (await machine.RunAsRootAsync("dscl", ".", "-read", $"/Users/{Account}")).ExitCode == 0
        || (await machine.RunAsRootAsync("dscl", ".", "-read", $"/Groups/{Account}")).ExitCode == 0;

    public override async Task<bool> IsKnownToTheServiceManagerAsync(ServiceMachine machine) =>
        (await machine.RunAsRootAsync("launchctl", "print", Job)).ExitCode == 0;
}
