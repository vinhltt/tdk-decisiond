using System.Diagnostics;
using Tdkd.Contracts;
using Tdkd.E2E.Tests.Support;
using Tdkd.TestSupport;
using Tdkd.TestSupport.Pty;

namespace Tdkd.E2E.Tests.Service;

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

    private const string AuthorityFile = "ca.pem";
    private const string ConsentVariable = "TDKD_SERVICE_TESTS";

    /// <summary>The client waits five seconds for an answer. The rest is for a slow machine.</summary>
    private static readonly TimeSpan PatienceOfTheClient = TimeSpan.FromSeconds(15);

    private readonly TemporaryDirectory _directory = new();
    private readonly List<string> _printed = [];
    private readonly List<string> _sharedFolders = [];

    private ServiceMachine(string agent) => Agent = agent;

    public static ServiceHost Host { get; } = OperatingSystem.IsMacOS() ? new LaunchdHost() : new SystemdHost();

    public static string Broker => $"{Host.Programs}/tdkd-broker";

    public static string Client => $"{Host.Programs}/tdkd";

    public static string Socket => $"{Host.Runtime}/broker.sock";

    public static string AllowedUsers => $"{Host.Settings}/allowed-users";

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
        await machine.RequireRootAsync("mkdir", "-p", Host.Programs);
        await machine.RequireRootAsync(
            "install", "-m", "0755", "-o", "0", "-g", "0", PublishedBinaries.Broker, PublishedBinaries.Client, Host.Programs);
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
            trust = ["--ca-file", _directory.PathOf(AuthorityFile)];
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
            result.ExitCode == 0,
            $"{string.Join(' ', arguments)}: exit code {result.ExitCode}\n{result.Screen}\n{await DescribeAsync()}");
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
                "-n", "-H", "-u", Agent, "--", "env", "-u", "XDG_CONFIG_HOME", "-u", "XDG_RUNTIME_DIR", "-u", "TDKD_PROFILE",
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

    /// <summary>The agent asks one yes or no question through the service.</summary>
    public Task<ProcessResult> AskAsync() => RunAsAgentAsync(
        Client, "is", "--question", "Is this a sample?", "--profile", Profile, "--provider", Endpoint);

    public Task SetBudgetAsync(string limit, int value) => RequireBrokerAsync(
        ["budget", "set", "--profile", Profile, "--provider", Endpoint, limit, $"{value}", "--service"]);

    /// <summary>
    /// For a service that does not answer: every command of the client ends soon and says how to get the service back.
    /// </summary>
    public async Task RequireClientNamesTheWayBackAsync()
    {
        const string request = """{"kind":"noul","question":"Is this a sample?","state":"Sample"}""";
        string[][] commands =
        [
            [Client, "status"],
            [Client, "is", "--question", "Is this a sample?", "--profile", Profile, "--provider", Endpoint],
            ["sh", "-c", $"echo '{request}' | {Client} decide --profile {Profile} --provider {Endpoint}"],
        ];
        foreach (var command in commands)
        {
            var watch = Stopwatch.StartNew();
            var result = await RunAsAgentAsync(command);
            var shown = $"{string.Join(' ', command)}: {result.ExitCode}\n{result.StandardOutput}{result.StandardError}";

            Assert.True(watch.Elapsed < PatienceOfTheClient, $"After {watch.Elapsed}: {shown}");
            Assert.True(result.ExitCode == (command is [_, "status"] ? ExitCodes.Success : ExitCodes.BrokerLocked), shown);
            Assert.Contains("not answering, although the broker service is installed", shown);
            Assert.Contains($"Ask the user to run '{Host.RestartCommand}' in their own terminal", shown);
        }
    }

    /// <summary>
    /// For a service that does not answer: neither the agent nor another user can listen where the clients look for it.
    /// </summary>
    public async Task RequireAddressIsClosedAsync()
    {
        var shared = SharedFolder();
        Assert.Equal(0, (await RunAsAgentAsync(Listen($"{shared}/sample.sock"))).ExitCode);

        string[][] attempts =
        [
            Listen(Socket),
            ["mv", Host.Runtime, $"{Host.Runtime}.old"],
            ["ln", "-s", shared, Host.Runtime],
            ["touch", $"{Host.Runtime}/sample"],
        ];
        foreach (var attempt in attempts)
        {
            Assert.True((await RunAsAgentAsync(attempt)).ExitCode != 0, $"The agent: {string.Join(' ', attempt)}");
            Assert.True((await RunAsStrangerAsync(attempt[0], attempt[1..])).ExitCode != 0, $"A stranger: {string.Join(' ', attempt)}");
        }

        // A service that was killed leaves its socket behind, so whoever wants the address has to delete that first.
        static string[] Listen(string path) =>
            ["perl", "-MIO::Socket::UNIX", "-e", "unlink $ARGV[0]; IO::Socket::UNIX->new(Local => $ARGV[0], Listen => 1) or die $!", path];
    }

    /// <returns>Zero when the service does not serve.</returns>
    public Task<int> ProcessIdAsync() => Host.ProcessIdAsync(this);

    /// <summary>What the service printed.</summary>
    public Task<string> LogAsync() => Host.LogAsync(this);

    /// <inheritdoc cref="ServiceHost.FilesBelowAsync"/>
    public Task<IReadOnlyList<string>> FilesBelowAsync(string path) => Host.FilesBelowAsync(this, path);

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

        Assert.Fail($"{expectation} did not happen in time\n{await DescribeAsync()}");
    }

    /// <summary>A folder that every user of the machine may write to.</summary>
    public string SharedFolder()
    {
        var folder = Directory.CreateDirectory(Path.Combine(CommonTemp, $"tdkd-shared-{Guid.NewGuid():N}")).FullName;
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

    /// <summary>On macOS every user has a folder for temporary files that is closed to the others.</summary>
    private static string CommonTemp => OperatingSystem.IsMacOS() ? "/private/tmp" : Path.GetTempPath();

    private async Task<string> DescribeAsync() => $"{await LogAsync()}\n{await Host.DescribeAsync(this)}";

    private string FileWith(SentinelKey secret) => secret.WriteTo(_directory);

    private ProcessResult Remember(ProcessResult result)
    {
        _printed.Add(result.StandardOutput);
        _printed.Add(result.StandardError);
        return result;
    }

    /// <summary>Does not use the program under test, so that one failure does not spoil the tests after it.</summary>
    private Task RemoveEverythingAsync() =>
        RequireRootAsync("sh", "-c", $"rm -f {Broker} {Client}\n{Host.RemovalScript}");
}
