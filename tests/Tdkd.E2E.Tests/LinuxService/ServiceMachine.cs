using System.Globalization;
using Tdkd.E2E.Tests.Support;
using Tdkd.TestSupport;
using Tdkd.TestSupport.Pty;

namespace Tdkd.E2E.Tests.LinuxService;

/// <summary>The service exists once on a machine, so its tests run one after another.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public static class ServiceTests
{
    public const string Name = "broker service";
}

/// <summary>
/// A machine where the broker becomes a real system service. The programs are installed for the whole system, commands of
/// the administrator go through sudo in a terminal, and the agent is a user without any further rights.
/// </summary>
/// <remarks>
/// This changes the accounts, the services and the programs of the machine. It happens only where the variable says that the
/// machine is thrown away afterwards; the script of the CI job sets it.
/// </remarks>
internal sealed class ServiceMachine : IAsyncDisposable
{
    public const string Profile = BrokerSandbox.Profile;
    public const string Endpoint = BrokerSandbox.Endpoint;
    public const string Unit = "tdkd-broker.service";
    public const string UnitFile = $"/etc/systemd/system/{Unit}";
    public const string Account = "_tdkd";
    public const string Data = "/var/lib/tdkd";
    public const string Settings = "/etc/tdkd";
    public const string Runtime = "/run/tdkd";
    public const string Socket = $"{Runtime}/broker.sock";
    public const string Credential = $"/run/credentials/{Unit}/identity";
    public const string Broker = $"{Programs}/tdkd-broker";
    public const string Client = $"{Programs}/tdkd";

    private const string Programs = "/usr/local/bin";
    private const string ConsentVariable = "TDKD_SERVICE_TESTS";

    private readonly TemporaryDirectory _directory = new();
    private readonly List<string> _printed = [];
    private readonly List<string> _sharedFolders = [];

    private ServiceMachine(string agent) => Agent = agent;

    /// <summary>A user without administrator rights, who may use the service.</summary>
    public string Agent { get; }

    /// <summary>Everything that the commands showed to any user.</summary>
    public string Printed => string.Join('\n', _printed);

    /// <summary>Puts the published programs in place. There is no service yet.</summary>
    public static async Task<ServiceMachine> StartAsync()
    {
        Assert.SkipUnless(
            Environment.GetEnvironmentVariable(ConsentVariable) == "1",
            $"Installs a system service, so it runs only on a machine that is thrown away ({ConsentVariable}=1)");
        var agent = Environment.GetEnvironmentVariable("TDKD_STANDARD_USER");
        Assert.False(string.IsNullOrEmpty(agent), "TDKD_STANDARD_USER names no user");
        var machine = new ServiceMachine(agent!);
        await machine.RemoveEverythingAsync();
        await machine.RequireRootAsync(
            "install", "--mode=0755", "--owner=root", "--group=root", PublishedBinaries.Broker, PublishedBinaries.Client, Programs);
        return machine;
    }

    /// <summary>
    /// Installs the service for the agent and stores one endpoint in its vault, next to a key of a built-in provider.
    /// </summary>
    /// <returns>The machine and the key of the endpoint.</returns>
    public static async Task<(ServiceMachine Machine, SentinelKey Key)> StartWithEndpointAsync(
        string origin, string? certificateAuthority = null)
    {
        var machine = await StartAsync();
        try
        {
            return (machine, await machine.SetUpAsync(origin, certificateAuthority));
        }
        catch
        {
            await machine.DisposeAsync();
            throw;
        }
    }

    /// <param name="certificateAuthority">Certificate in PEM form that the endpoint is checked against.</param>
    public async Task<SentinelKey> SetUpAsync(string origin, string? certificateAuthority = null)
    {
        await RequireBrokerAsync(["service", "install", "--user", Agent]);
        await ProvisionAsync(SentinelKey.Create());
        return await AddEndpointAsync(origin, certificateAuthority);
    }

    public Task<PtyResult> ProvisionAsync(SentinelKey key) => RequireBrokerAsync(
        ["provision", "--profile", Profile, "--provider", "openrouter"],
        PtyStep.TypeFile("Key for openrouter (not shown while you type): ", FileWith(key)));

    private async Task<SentinelKey> AddEndpointAsync(string origin, string? certificateAuthority)
    {
        var key = SentinelKey.Create();
        string[] trust = [];
        if (certificateAuthority is not null)
        {
            trust = ["--ca-file", _directory.PathOf("ca.pem")];
            await File.WriteAllTextAsync(trust[1], certificateAuthority, TestContext.Current.CancellationToken);
        }

        await RequireBrokerAsync(
            [
                "endpoint", "add", Endpoint, "--profile", Profile, "--origin", origin, "--format", "systemone",
                "--auth-header", "x-api-key", "--service", .. trust,
            ],
            [PtyStep.TypeFile("Enter for none): ", FileWith(key)), .. BrokerSandbox.AgreeToHttp(origin)]);
        return key;
    }

    /// <summary>Runs the installed broker with sudo in a terminal, as the administrator does.</summary>
    public async Task<PtyResult> RunBrokerAsync(IReadOnlyList<string> arguments, params PtyStep[] steps)
    {
        var result = await PtyHarness.RunAsync(new PtyCommand("sudo", ["-n", Broker, .. arguments])
        {
            Steps = steps,
            Timeout = TimeSpan.FromMinutes(2),
        });
        _printed.Add(result.Screen);
        return result;
    }

    /// <summary>Runs any other program with sudo in a terminal.</summary>
    public Task<PtyResult> RunAsRootInTerminalAsync(params string[] command) =>
        PtyHarness.RunAsync(new PtyCommand("sudo", ["-n", .. command]));

    public async Task<PtyResult> RequireBrokerAsync(IReadOnlyList<string> arguments, params PtyStep[] steps)
    {
        var result = await RunBrokerAsync(arguments, steps);
        Assert.True(
            result.ExitCode == 0, $"{string.Join(' ', arguments)}: exit code {result.ExitCode}\n{result.Screen}\n{await JournalAsync()}");
        return result;
    }

    /// <remarks>
    /// A machine may set variables for everybody in /etc/environment, and sudo adds them. Some CI images name the folders of
    /// their own user there, which the agent cannot read.
    /// </remarks>
    public async Task<ProcessResult> RunAsAgentAsync(params string[] command) =>
        Remember(await ProcessRunner.RunAsync(
            "sudo",
            [
                "-n", "-H", "-u", Agent, "--", "env", "--unset=XDG_CONFIG_HOME", "--unset=XDG_RUNTIME_DIR", "--unset=TDKD_PROFILE",
                .. command,
            ],
            Options));

    /// <summary>Runs a command as the user of the tests, who is not on the list of the service.</summary>
    public async Task<ProcessResult> RunAsStrangerAsync(string file, params string[] arguments) =>
        Remember(await ProcessRunner.RunAsync(file, arguments, Options));

    /// <summary>Not part of <see cref="Printed"/>, because root may see everything.</summary>
    public Task<ProcessResult> RunAsRootAsync(params string[] command) =>
        ProcessRunner.RunAsync("sudo", ["-n", "--", .. command], Options with { Timeout = TimeSpan.FromMinutes(2) });

    public async Task<string> RequireRootAsync(params string[] command)
    {
        var result = await RunAsRootAsync(command);
        Assert.True(result.ExitCode == 0, $"{string.Join(' ', command)}: {result.ExitCode}\n{result.StandardError}");
        return result.StandardOutput;
    }

    /// <summary>
    /// Says whether this machine can encrypt a credential, without asking the program under test. Where it can, the service
    /// has to keep its identity encrypted.
    /// </summary>
    public async Task<bool> CanEncryptAsync() =>
        (await RunAsRootAsync("sh", "-c", "echo sample | systemd-creds encrypt --name=sample - - | systemd-creds decrypt --name=sample - -"))
            .StandardOutput.Trim() == "sample";

    /// <summary>The agent asks one yes or no question through the service.</summary>
    public Task<ProcessResult> AskAsync() => RunAsAgentAsync(
        Client, "is", "--question", "Is this a sample?", "--profile", Profile, "--provider", Endpoint);

    public async Task<int> ProcessIdAsync() => int.Parse(
        await RequireRootAsync("systemctl", "show", Unit, "--property=MainPID", "--value"), CultureInfo.InvariantCulture);

    public async Task<string> JournalAsync() =>
        (await RunAsRootAsync("journalctl", "--unit", Unit, "--no-pager", "--output=cat")).StandardOutput;

    /// <summary>Owner, group, mode and path of everything below a folder.</summary>
    public async Task<IReadOnlyList<string>> FilesBelowAsync(string folder) =>
        (await RequireRootAsync("find", folder, "-printf", "%u:%g %m %p\\n"))
            .Split('\n', StringSplitOptions.RemoveEmptyEntries);

    public async Task<bool> ExistsAsync(string path) => (await RunAsRootAsync("test", "-e", path)).ExitCode == 0;

    public async Task WaitUntilAsync(Func<Task<bool>> condition, string expectation)
    {
        for (var attempt = 0; attempt < 150; attempt++)
        {
            if (await condition())
            {
                return;
            }

            await Task.Delay(200, TestContext.Current.CancellationToken);
        }

        Assert.Fail($"{expectation} did not happen in time\n{await JournalAsync()}");
    }

    /// <summary>A folder that every user of the machine may write to.</summary>
    public string SharedFolder()
    {
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"tdkd-shared-{Guid.NewGuid():N}")).FullName;
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(folder, (UnixFileMode)0b111_111_111);
        }

        _sharedFolders.Add(folder);
        return folder;
    }

    public async ValueTask DisposeAsync()
    {
        await RemoveEverythingAsync();
        foreach (var folder in _sharedFolders)
        {
            await RequireRootAsync("rm", "-rf", folder);
        }

        _directory.Dispose();
    }

    /// <summary>No variable of the test run may select another profile or another place for the settings.</summary>
    private ProcessOptions Options => new()
    {
        WorkingDirectory = "/",
        Environment = new Dictionary<string, string?>
        {
            ["TDKD_PROFILE"] = null,
            ["XDG_CONFIG_HOME"] = _directory.PathOf("config"),
            ["XDG_RUNTIME_DIR"] = _directory.PathOf("run"),
        },
    };

    private string FileWith(SentinelKey secret) => secret.WriteTo(_directory);

    private ProcessResult Remember(ProcessResult result)
    {
        _printed.Add(result.StandardOutput);
        _printed.Add(result.StandardError);
        return result;
    }

    /// <summary>Does not use the program under test, so that one failure does not spoil the tests after it.</summary>
    private Task RemoveEverythingAsync() => RequireRootAsync(
        "sh", "-c",
        $"""
        systemctl disable --now {Unit} 2>/dev/null
        rm -rf {UnitFile} {UnitFile}.d {Settings} {Data} {Runtime} {Broker} {Client}
        systemctl daemon-reload
        systemctl reset-failed {Unit} 2>/dev/null
        ! id {Account} >/dev/null 2>&1 || userdel {Account}
        """);
}
