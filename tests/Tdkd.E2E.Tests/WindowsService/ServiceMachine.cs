using System.Diagnostics;
using System.Globalization;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using System.Text.RegularExpressions;
using Tdkd.Contracts;
using Tdkd.Contracts.Configuration;
using Tdkd.Contracts.Protocol;
using Tdkd.E2E.Tests.Support;
using Tdkd.TestSupport;
using Tdkd.TestSupport.Pty;
using Tdkd.TestSupport.Windows;

namespace Tdkd.E2E.Tests.WindowsService;

/// <summary>The service exists once on a machine, so its tests run one after another.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public static class ServiceTests
{
    public const string Name = "broker service of Windows";
}

/// <summary>
/// A machine where the broker becomes a real service of Windows. The tests run as an administrator, whose commands get a
/// terminal of their own. The agent is a user without any further rights, and there is an administrator who works without
/// having asked Windows for those rights.
/// </summary>
/// <remarks>
/// This changes the services, the folders and the programs of the machine. It happens only where the variable says that the
/// machine is thrown away afterwards; the script of the CI job sets it.
/// </remarks>
[SupportedOSPlatform("windows")]
internal sealed partial class ServiceMachine : IAsyncDisposable
{
    public const string Profile = BrokerSandbox.Profile;
    public const string Endpoint = BrokerSandbox.Endpoint;
    public const string Service = BrokerAddress.WindowsServiceName;

    private const string ConsentVariable = "TDKD_SERVICE_TESTS";

    /// <summary>What the install script sets for the programs of the whole computer.</summary>
    private const string OnlyAdministratorsWrite =
        "O:BAG:BAD:PAI(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;0x1200a9;;;BU)(A;OICI;0x1200a9;;;OW)";

    private static readonly string ProgramData =
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);

    private readonly TemporaryDirectory _directory = new();
    private readonly List<string> _printed = [];
    private readonly string _shared = Path.Combine(ProgramData, $"tdkd-shared-{Guid.NewGuid():N}");

    private ServiceMachine(WindowsUser agent, WindowsUser administrator)
    {
        Agent = agent;
        Administrator = administrator;
    }

    public static string Settings => Path.Combine(ProgramData, "tdkd");

    public static string Data => Path.Combine(Settings, "data");

    public static string Programs =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "tdkd");

    public static string Broker => Path.Combine(Programs, "tdkd-broker.exe");

    public static string Client => Path.Combine(Programs, "tdkd.exe");

    public static string Pipe => BrokerAddress.ForService(OsFamily.Windows).Location;

    /// <summary>A user without administrator rights.</summary>
    public WindowsUser Agent { get; }

    /// <summary>An administrator whose programs run without those rights, as everything does that is started in the usual way.</summary>
    public WindowsUser Administrator { get; }

    /// <summary>Everything that the commands showed to any user.</summary>
    public string Printed => string.Join('\n', _printed);

    /// <summary>Puts the published programs in place. There is no service yet.</summary>
    public static async Task<ServiceMachine> StartAsync()
    {
        Assert.SkipUnless(
            OperatingSystem.IsWindows() && Environment.GetEnvironmentVariable(ConsentVariable) == "1",
            $"Installs a service of Windows, so it runs only on a machine that is thrown away ({ConsentVariable}=1)");
        Assert.True(Environment.IsPrivilegedProcess, "Needs an administrator");
        var agent = await WindowsUser.FromVariableAsync("TDKD_STANDARD_USER_CREDENTIAL");
        var administrator = await WindowsUser.FromVariableAsync("TDKD_ADMINISTRATOR_CREDENTIAL");
        Assert.True(agent is not null && administrator is not null, "No other users to run programs as");
        var machine = new ServiceMachine(agent!, administrator!);
        await RemoveEverythingAsync();
        CreateClosedFolder(Programs);
        foreach (var (program, target) in new[] { (PublishedBinaries.Broker, Broker), (PublishedBinaries.Client, Client) })
        {
            File.Copy(program, target);
            GiveTo(target, WellKnownSidType.BuiltinAdministratorsSid);
        }

        machine.CreateSharedFolder();
        return machine;
    }

    /// <summary>Installs the service for the agent and stores one endpoint in its vault, next to a key of a built-in provider.</summary>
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
        await RequireBrokerAsync(["service", "install", "--user", Agent.Name, "--user", Administrator.Name]);
        await ProvisionAsync(SentinelKey.Create());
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

    public Task<PtyResult> ProvisionAsync(SentinelKey key) => RequireBrokerAsync(
        ["provision", "--profile", Profile, "--provider", "openrouter"],
        PtyStep.TypeFile("Key for openrouter (not shown while you type): ", FileWith(key)));

    /// <summary>Runs the installed broker in a terminal of an administrator.</summary>
    public Task<PtyResult> RunBrokerAsync(IReadOnlyList<string> arguments, params PtyStep[] steps) =>
        RunInTerminalAsync(Broker, arguments, steps);

    public async Task<PtyResult> RunInTerminalAsync(string program, IReadOnlyList<string> arguments, params PtyStep[] steps)
    {
        var result = await PtyHarness.RunAsync(new PtyCommand(program, arguments)
        {
            Steps = steps,
            Timeout = TimeSpan.FromMinutes(2),
        });
        _printed.Add(result.Screen);
        return result;
    }

    public async Task<PtyResult> RequireBrokerAsync(IReadOnlyList<string> arguments, params PtyStep[] steps)
    {
        PtyResult result;
        try
        {
            result = await RunBrokerAsync(arguments, steps);
        }
        catch (TimeoutException exception)
        {
            throw new TimeoutException($"{exception.Message}\n{await DescribeAsync()}", exception);
        }

        if (result.ExitCode != ExitCodes.Success)
        {
            Assert.Fail($"{string.Join(' ', arguments)}: exit code {result.ExitCode}\n{result.Screen}\n{await DescribeAsync()}");
        }

        return result;
    }

    /// <summary>Runs a program as another user, with settings in a folder that this user can write to.</summary>
    public async Task<ProcessResult> RunAsAsync(WindowsUser user, string input, string program, params string[] arguments)
    {
        var result = await ProcessRunner.RunAsync(program, arguments, OptionsFor(user) with { StandardInput = input });
        _printed.Add(result.StandardOutput);
        _printed.Add(result.StandardError);
        return result;
    }

    public Task<ProcessResult> RunAsAgentAsync(string program, params string[] arguments) =>
        RunAsAsync(Agent, "", program, arguments);

    /// <summary>Runs one of the helpers of the tests as another user.</summary>
    public Task<ProcessResult> RunHelperAsync(WindowsUser user, string input, params string[] arguments) =>
        RunAsAsync(user, input, DotnetHost.FileName, [Helper, .. arguments]);

    /// <summary>Starts a program that serves the pipe of the service as another user, and waits until it does.</summary>
    public async Task<Squatter> TakePipeAsync(WindowsUser user, string recordFile)
    {
        var process = ProcessRunner.Start(DotnetHost.FileName, [Helper, "listen", Pipe, recordFile], OptionsFor(user));
        var line = await process.StandardOutput.ReadLineAsync(TestContext.Current.CancellationToken)
            .AsTask().WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
        if (line != "listening")
        {
            Assert.Fail($"Nobody listens: {line}{await process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken)}");
        }

        return new Squatter(process);
    }

    private static string Helper => Path.Combine(AppContext.BaseDirectory, "Tdkd.TestSupport.dll");

    private ProcessOptions OptionsFor(WindowsUser user)
    {
        var home = Path.Combine(_shared, user.Name);
        var environment = new Dictionary<string, string?>
        {
            ["USERNAME"] = user.Name,
            ["USERPROFILE"] = home,
            ["TDKD_PROFILE"] = null,
        };
        foreach (var (name, folder) in new[] { ("APPDATA", "Roaming"), ("LOCALAPPDATA", "Local"), ("TEMP", "Temp"), ("TMP", "Temp") })
        {
            environment[name] = Directory.CreateDirectory(Path.Combine(home, folder)).FullName;
        }

        return new ProcessOptions
        {
            User = user,
            Environment = environment,
            WorkingDirectory = home,
            Timeout = TimeSpan.FromMinutes(2),
        };
    }

    /// <summary>Opens the process as another user and looks for the key in its memory.</summary>
    public async Task<ProcessAccess> ProbeAsync(WindowsUser user, int process, SentinelKey key)
    {
        var result = await RunHelperAsync(user, key.Value, "probe-process", $"{process}");
        Assert.True(result.ExitCode == 0, result.StandardOutput + result.StandardError);
        return JsonSerializer.Deserialize<ProcessAccess>(result.StandardOutput)!;
    }

    /// <summary>The agent asks one yes or no question through the service.</summary>
    public Task<ProcessResult> AskAsync() => AskAsync(Agent);

    public Task<ProcessResult> AskAsync(WindowsUser user) => RunAsAsync(
        user, "", Client, "is", "--question", "Is this a sample?", "--profile", Profile, "--provider", Endpoint);

    public async Task RequireAnswerAsync()
    {
        var answer = await AskAsync();
        if (answer.ExitCode != ExitCodes.Success)
        {
            Assert.Fail($"Exit code {answer.ExitCode}\n{answer.StandardOutput}\n{answer.StandardError}\n{await DescribeAsync()}");
        }
    }

    /// <summary>Runs a program of Windows as the administrator of the tests.</summary>
    public static Task<ProcessResult> RunAsync(string program, params string[] arguments) => ProcessRunner.RunAsync(program, arguments);

    public static async Task<string> RequireAsync(string program, params string[] arguments)
    {
        var result = await RunAsync(program, arguments);
        Assert.True(
            result.ExitCode == 0,
            $"{program} {string.Join(' ', arguments)}: {result.ExitCode}\n{result.StandardOutput}\n{result.StandardError}");
        return result.StandardOutput;
    }

    /// <summary>Asks the service manager. Zero means that the service does not run.</summary>
    public static async Task<int> ProcessIdAsync() =>
        int.Parse(ProcessIdLine().Match((await RunAsync("sc.exe", "queryex", Service)).StandardOutput).Groups[1].ValueSpan, CultureInfo.InvariantCulture);

    public static async Task<string> StateAsync() =>
        StateLine().Match((await RunAsync("sc.exe", "query", Service)).StandardOutput).Groups[1].Value;

    public async Task WaitUntilAsync(Func<Task<bool>> condition, string expectation)
    {
        var waiting = Stopwatch.StartNew();
        while (!await condition())
        {
            if (waiting.Elapsed > TimeSpan.FromSeconds(45))
            {
                Assert.Fail($"{expectation} did not happen in time\n{await DescribeAsync()}");
            }

            await Task.Delay(200, TestContext.Current.CancellationToken);
        }
    }

    /// <summary>The messages of the service since its source was registered, the newest first.</summary>
    public static async Task<string> MessagesAsync() => (await RunAsync(
        "wevtutil.exe", "qe", "Application", $"/q:*[System[Provider[@Name='{Service}']]]", "/c:20", "/rd:true", "/f:text")).StandardOutput;

    /// <summary>Everything that helps to find out why something failed.</summary>
    public static async Task<string> DescribeAsync()
    {
        var parts = new List<string>();
        foreach (var command in new string[][]
        {
            ["sc.exe", "queryex", Service], ["sc.exe", "qc", Service], ["sc.exe", "qfailure", Service],
            ["wevtutil.exe", "qe", "Application", $"/q:*[System[Provider[@Name='{Service}']]]", "/c:3", "/rd:true", "/f:text"],
            ["wevtutil.exe", "qe", "System", "/q:*[System[Provider[@Name='Service Control Manager']]]", "/c:5", "/rd:true", "/f:text"],
            ["icacls.exe", Settings, "/t", "/c"],
        })
        {
            var result = await RunAsync(command[0], command[1..]);
            parts.Add($"--- {string.Join(' ', command)}\n{result.StandardOutput}{result.StandardError}");
        }

        return string.Join('\n', parts);
    }

    /// <summary>Creates a file that only the administrator can read.</summary>
    public string FileWith(SentinelKey secret) => secret.WriteTo(_directory);

    /// <summary>A path in a folder where every user may read, write and run programs.</summary>
    public string SharedFile(string name) => Path.Combine(_shared, name);

    public static void GiveTo(string path, WellKnownSidType owner)
    {
        var security = new FileSecurity();
        security.SetOwner(new SecurityIdentifier(owner, null));
        new FileInfo(path).SetAccessControl(security);
    }

    public async ValueTask DisposeAsync()
    {
        await RemoveEverythingAsync();
        await DeleteAsync(_shared);
        _directory.Dispose();
    }

    private static void CreateClosedFolder(string path)
    {
        var security = new DirectorySecurity();
        security.SetSecurityDescriptorSddlForm(OnlyAdministratorsWrite);
        new DirectoryInfo(path).Create(security);
    }

    private void CreateSharedFolder()
    {
        var security = new DirectorySecurity();
        security.SetSecurityDescriptorSddlForm("O:BAG:BAD:PAI(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;0x1301bf;;;BU)");
        new DirectoryInfo(_shared).Create(security);
    }

    /// <summary>Does not use the program under test, so that one failure does not spoil the tests after it.</summary>
    private static async Task RemoveEverythingAsync()
    {
        // Marked for deletion first, so that the service manager does not start it again after the next line.
        await RunAsync("sc.exe", "delete", Service);
        await RunAsync("taskkill.exe", "/f", "/im", "tdkd-broker.exe");
        var waiting = Stopwatch.StartNew();
        while ((await RunAsync("sc.exe", "query", Service)).ExitCode != NoSuchService)
        {
            Assert.True(waiting.Elapsed < TimeSpan.FromSeconds(30), "The service is still there");
            await Task.Delay(200);
        }

        await RunAsync("reg.exe", "delete", $@"HKLM\SYSTEM\CurrentControlSet\Services\EventLog\Application\{Service}", "/f");
        await DeleteAsync(Settings);
        await DeleteAsync(Programs);
    }

    public const int NoSuchService = 1060; // ERROR_SERVICE_DOES_NOT_EXIST

    private static async Task DeleteAsync(string folder)
    {
        var waiting = Stopwatch.StartNew();
        while (Directory.Exists(folder))
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException && waiting.Elapsed < TimeSpan.FromSeconds(15))
            {
                // Windows keeps the file of a program in use for a moment after the program ended.
                await Task.Delay(200);
            }
        }
    }

    /// <summary>A program of a user that holds the name of the pipe until it is disposed.</summary>
    internal sealed class Squatter(Process process) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            using (process)
            {
                process.StandardInput.Close();
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
                Assert.Equal(0, process.ExitCode);
            }
        }
    }

    [GeneratedRegex(@"PID\s+:\s+(\d+)")]
    private static partial Regex ProcessIdLine();

    [GeneratedRegex(@"STATE\s+:\s+\d+\s+(\w+)")]
    private static partial Regex StateLine();
}
