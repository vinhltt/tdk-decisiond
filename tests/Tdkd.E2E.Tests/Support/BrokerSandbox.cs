using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using Tdkd.Contracts;
using Tdkd.TestSupport;
using Tdkd.TestSupport.Memory;
using Tdkd.TestSupport.Pty;
using Tdkd.TestSupport.Sockets;

namespace Tdkd.E2E.Tests.Support;

/// <param name="Setup">What the command showed, the secrets included.</param>
internal sealed record GeneratedSecrets(PtyResult Setup, string Passphrase, string RecoveryKey);

/// <summary>
/// A user of their own for one test: home directory, settings, vault and socket, all in a temporary directory. It runs the
/// published programs the way that user would and remembers everything they printed.
/// </summary>
internal sealed class BrokerSandbox : IAsyncDisposable
{
    public const string Profile = "sample-dev";
    public const string Endpoint = "sample-gw";
    public const string VaultPrompt = "Vault passphrase: ";

    private static readonly string[] OutsideSettings =
    [
        "TDKD_PROFILE", "HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY", "NO_PROXY", "http_proxy", "https_proxy", "all_proxy",
        "SSL_CERT_FILE", "SSL_CERT_DIR",
    ];

    private readonly TemporaryDirectory _secrets = new();
    private readonly TemporaryDirectory _user = new();
    private readonly ConcurrentQueue<string> _printed = new();
    private readonly HashSet<int> _daemons = [];

    /// <param name="broker">The released broker when null.</param>
    /// <param name="neverUnlocks">The test only creates and edits the vault, which works on Windows as well.</param>
    public BrokerSandbox(string? broker = null, bool neverUnlocks = false)
    {
        if (!neverUnlocks || !OperatingSystem.IsWindows())
        {
            Requirements.Linux();
        }

        Broker = broker ?? PublishedBinaries.Broker;
        Client = PublishedBinaries.Client;
        PassphraseFile = FileWith(Passphrase);

        var environment = OutsideSettings.ToDictionary(name => name, _ => (string?)null);
        foreach (var (name, folder) in new[]
        {
            ("HOME", "home"), ("XDG_CONFIG_HOME", "config"), ("XDG_DATA_HOME", "data"), ("XDG_STATE_HOME", "state"),
            ("XDG_RUNTIME_DIR", "run"), ("USERPROFILE", "profile"), ("LOCALAPPDATA", "local"),
        })
        {
            environment[name] = Directory.CreateDirectory(_user.PathOf(folder)).FullName;
        }

        Environment = environment;
    }

    public string Broker { get; }

    public string Client { get; }

    public SentinelKey Passphrase { get; } = SentinelKey.Create();

    public string PassphraseFile { get; }

    public IReadOnlyDictionary<string, string?> Environment { get; }

    /// <summary>Everything the programs stored for this user.</summary>
    public string UserDirectory => _user.Root;

    public string ConfigFile => FileOf("config", "config.json");

    public string VaultFile => FileOf("data", "vault.age");

    public string IdentityFile => FileOf("data", "identity.age");

    public string AuditLog => _user.PathOf("state", "tdkd", "audit.log");

    public string SocketPath => _user.PathOf("run", "tdkd", "broker.sock");

    /// <summary>Everything the programs printed, on the terminal and on both streams.</summary>
    public string Printed => string.Join('\n', _printed);

    /// <summary>Creates a file that belongs to the test and not to the user, so scans of the user's files skip it.</summary>
    public string FileWith(SentinelKey secret) => secret.WriteTo(_secrets);

    public string TestFile(string name) => _secrets.PathOf(name);

    public string UserFile(string name) => _user.PathOf(name);

    /// <summary>Runs the broker in a terminal. Standard output and error are separate from that terminal.</summary>
    public async Task<PtyResult> RunBrokerAsync(
        IReadOnlyList<string> arguments, IReadOnlyList<PtyStep> steps, IReadOnlyDictionary<string, string?>? more = null)
    {
        // The extra variables go only to the broker, not to the programs that make up the terminal. On Windows there are none.
        var settings = OperatingSystem.IsWindows()
            ? []
            : (more ?? new Dictionary<string, string?>()).Select(variable => $"{variable.Key}={variable.Value}").ToList();
        var result = await PtyHarness.RunAsync(new PtyCommand(
            settings.Count == 0 ? Broker : "/usr/bin/env", settings.Count == 0 ? arguments : [.. settings, Broker, .. arguments])
        {
            Environment = OperatingSystem.IsWindows() ? Merge(Environment, more) : Environment,
            Steps = steps,
            RedirectStandardStreams = true,
        });
        Remember(result.Screen, result.StandardOutput, result.StandardError);
        return result;
    }

    /// <summary>Runs a command that first asks for the passphrase of the vault, and expects it to succeed.</summary>
    public async Task<PtyResult> RunVaultCommandAsync(IReadOnlyList<string> arguments, params PtyStep[] steps)
    {
        var result = await RunBrokerAsync(arguments, [PtyStep.TypeFile(VaultPrompt, PassphraseFile), .. steps]);
        AssertSuccess(result, string.Join(' ', arguments));
        return result;
    }

    /// <summary>Creates a vault with <see cref="Passphrase"/> and without a recovery key.</summary>
    public async Task SetUpAsync() => AssertSuccess(
        await RunBrokerAsync(
            ["setup"],
            [
                PtyStep.TypeText("Generate a strong passphrase for you? [Y/n] ", "n\n"),
                PtyStep.TypeFile("New passphrase: ", PassphraseFile),
                PtyStep.TypeFile("Type it again: ", PassphraseFile),
                PtyStep.TypeText("Create a recovery key? [Y/n] ", "n\n"),
            ]),
        "setup");

    /// <summary>
    /// Creates a vault with a generated passphrase and a recovery key, and reads both from the terminal like the user does.
    /// This terminal shows them on purpose, so it is not part of <see cref="Printed"/>.
    /// </summary>
    public async Task<GeneratedSecrets> SetUpWithGeneratedSecretsAsync()
    {
        var setup = await PtyHarness.RunAsync(new PtyCommand(Broker, ["setup"])
        {
            Environment = Environment,
            RedirectStandardStreams = true,
            Steps =
            [
                PtyStep.TypeText("Generate a strong passphrase for you? [Y/n] ", "\n"),
                PtyStep.TypeFromScreen(
                    "Type the passphrase to confirm that you saved it: ", screen => ShownAfter(screen, "Your passphrase:") + "\n"),
                PtyStep.TypeText("Create a recovery key? [Y/n] ", "\n"),
                PtyStep.TypeFromScreen(
                    "characters to confirm that you saved it: ",
                    screen => ShownAfter(screen, "Your recovery key:")[^6..] + "\n"),
            ],
        });
        AssertSuccess(setup, "setup");
        return new GeneratedSecrets(
            setup,
            ShownAfter(setup.Screen, "Your passphrase:"),
            ShownAfter(setup.Screen, "Your recovery key:"));
    }

    /// <summary>The line that stands between two empty lines below a heading.</summary>
    private static string ShownAfter(string screen, string heading) =>
        screen[(screen.IndexOf(heading, StringComparison.Ordinal) + heading.Length)..]
            .Split("\r\n", StringSplitOptions.RemoveEmptyEntries)[0];

    /// <summary>Writes any text to a private file of the test, to be typed with <see cref="PtyStep.TypeFile"/>.</summary>
    public string FileWith(string text)
    {
        var file = TestFile($"text-{Guid.NewGuid():N}");
        File.WriteAllText(file, text);
        return file;
    }

    /// <summary>Creates a vault with one profile, <see cref="Profile"/>, and one endpoint in it, <see cref="Endpoint"/>.</summary>
    /// <returns>The key of the endpoint.</returns>
    public async Task<SentinelKey> SetUpWithEndpointAsync(string origin, string? caFile = null)
    {
        await SetUpAsync();
        await AddProfileAsync(Profile);
        return await AddEndpointAsync(Profile, Endpoint, origin, caFile);
    }

    public Task AddProfileAsync(string name) => RunVaultCommandAsync(["profile", "add", name]);

    public async Task<SentinelKey> AddEndpointAsync(
        string profile, string name, string origin, string? caFile = null, string format = "systemone",
        string header = "Authorization")
    {
        var key = SentinelKey.Create();
        string[] trust = caFile is null ? [] : ["--ca-file", caFile];
        await RunVaultCommandAsync(
            [
                "endpoint", "add", name, "--profile", profile, "--origin", origin, "--format", format,
                "--auth-header", header, .. trust,
            ],
            PtyStep.TypeFile("Enter for none): ", FileWith(key)));
        return key;
    }

    public Task<PtyResult> TryUnlockAsync(IReadOnlyList<string> options, params PtyStep[] steps) =>
        TryUnlockAsync(options, null, steps);

    public async Task<PtyResult> TryUnlockAsync(
        IReadOnlyList<string> options, IReadOnlyDictionary<string, string?>? more, params PtyStep[] steps)
    {
        var result = await RunBrokerAsync(
            ["unlock", .. options], [PtyStep.TypeFile(VaultPrompt, PassphraseFile), .. steps], more);
        if (result.ExitCode == ExitCodes.Success)
        {
            _daemons.Add(UnixSocketPeer.ProcessIdOf(SocketPath));
        }

        return result;
    }

    /// <returns>The process id of the broker that now serves.</returns>
    public async Task<int> UnlockAsync(params string[] options)
    {
        AssertSuccess(await TryUnlockAsync(options), "unlock");
        return UnixSocketPeer.ProcessIdOf(SocketPath);
    }

    /// <summary>
    /// Unlocks from a program that then tries to read the memory of the daemon. The daemon keeps running.
    /// </summary>
    /// <param name="marker">Value of a variable in the environment of the broker.</param>
    public async Task<DaemonProbeReport> UnlockAndProbeAsync(
        SentinelKey key, SentinelKey marker, string? debugger = null, string? coreFile = null)
    {
        var options = new DaemonProbeOptions
        {
            Broker = Broker,
            BrokerArguments = ["unlock"],
            SocketPath = SocketPath,
            KeyFile = FileWith(key),
            MarkerFile = FileWith(marker),
            Warmup = [Client, "is", "--question", "Is this a sample?"],
            ReportFile = TestFile("report.json"),
            Debugger = debugger,
            CoreFile = coreFile,
        };
        await PtyHarness.RunAsync(DaemonProbe.CommandFor(options, TestFile("probe.json")) with
        {
            Environment = new Dictionary<string, string?>(Environment) { ["SAMPLE_MARKER"] = marker.Value },
            Steps = [PtyStep.TypeFile(VaultPrompt, PassphraseFile)],
            Timeout = TimeSpan.FromMinutes(2),
        });
        _daemons.Add(UnixSocketPeer.ProcessIdOf(SocketPath));
        return DaemonProbe.ReadReport(options.ReportFile);
    }

    public async Task LockAsync() =>
        Assert.Equal(ExitCodes.Success, (await RunBrokerWithoutTerminalAsync("lock")).ExitCode);

    /// <summary>Runs the broker as an agent or a background job would: it cannot open a terminal.</summary>
    /// <param name="input">Given on standard input, as someone who tries to pipe a secret would do.</param>
    public async Task<ProcessResult> RunBrokerWithoutTerminalAsync(IReadOnlyList<string> arguments, string input) =>
        Remember(await NoControllingTerminal.RunAsync(
            Broker, arguments, new ProcessOptions { Environment = Environment, StandardInput = input }));

    public Task<ProcessResult> RunBrokerWithoutTerminalAsync(params string[] arguments) =>
        RunBrokerWithoutTerminalAsync(arguments, "");

    public Task<ProcessResult> RunClientAsync(params string[] arguments) => RunClientInAsync(null, arguments);

    public async Task<ProcessResult> RunClientInAsync(
        string? directory, IReadOnlyList<string> arguments, IReadOnlyDictionary<string, string?>? more = null, string input = "") =>
        Remember(await ProcessRunner.RunAsync(Client, arguments, new ProcessOptions
        {
            Environment = Merge(Environment, more),
            WorkingDirectory = directory ?? UserDirectory,
            StandardInput = input,
        }));

    /// <summary>Asks one yes or no question with the settings of this user.</summary>
    public Task<ProcessResult> AskAsync(params string[] options) =>
        RunClientAsync(["is", "--question", "Is this a sample?", .. options]);

    /// <summary>Runs any other program as this user, for example <c>env</c>.</summary>
    public async Task<ProcessResult> RunAsync(string program, params string[] arguments) =>
        Remember(await ProcessRunner.RunAsync(program, arguments, new ProcessOptions { Environment = Environment }));

    public BrokerConnection Connect() => new(SocketPath);

    public static async Task WaitForEndAsync(int process)
    {
        var deadline = Stopwatch.StartNew();
        while (IsRunning(process))
        {
            Assert.True(deadline.Elapsed < TimeSpan.FromSeconds(15), $"Process {process} is still running");
            await Task.Delay(20);
        }
    }

    public static bool IsRunning(int process)
    {
        try
        {
            // A process that ended stays in the list until its parent asks for the exit code.
            var stat = File.ReadAllText($"/proc/{process}/stat");
            return stat[(stat.LastIndexOf(')') + 2)..][0] is not ('Z' or 'X');
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static async Task SendSignalAsync(string signal, int process) =>
        await ProcessRunner.RunAsync("kill", [$"-{signal}", $"{process}"]);

    /// <summary>Neither the files of the user nor anything that was printed holds one of the secrets.</summary>
    public void AssertNothingLeaked(params SentinelKey[] secrets)
    {
        Assert.Empty(LeakScan.FilesWith(UserDirectory, secrets));
        var printed = Encoding.UTF8.GetBytes(Printed);
        Assert.DoesNotContain(secrets, secret => LeakScan.IsIn(secret, printed));
    }

    /// <summary>Names the files of the user that contain a text.</summary>
    public IReadOnlyList<string> FilesWithText(string text) =>
    [
        .. LeakScan.FilesBelow(UserDirectory).Where(file => File.ReadAllBytes(file).AsSpan().IndexOf(Encoding.UTF8.GetBytes(text)) >= 0),
    ];

    public static void AssertSuccess(PtyResult result, string command) => Assert.True(
        result.ExitCode == ExitCodes.Success, $"{command} ended with {result.ExitCode}: {result.StandardError}");

    public async ValueTask DisposeAsync()
    {
        foreach (var daemon in _daemons.Where(IsRunning))
        {
            await SendSignalAsync("KILL", daemon);
            await WaitForEndAsync(daemon);
        }

        _user.Dispose();
        _secrets.Dispose();
    }

    /// <summary>Windows keeps everything of the broker in one folder.</summary>
    private string FileOf(string folder, string name) =>
        OperatingSystem.IsWindows() ? _user.PathOf("local", "tdkd", name) : _user.PathOf(folder, "tdkd", name);

    private static IReadOnlyDictionary<string, string?> Merge(
        IReadOnlyDictionary<string, string?> variables, IReadOnlyDictionary<string, string?>? more)
    {
        var all = new Dictionary<string, string?>(variables);
        foreach (var (name, value) in more ?? new Dictionary<string, string?>())
        {
            all[name] = value;
        }

        return all;
    }

    private ProcessResult Remember(ProcessResult result)
    {
        Remember(result.StandardOutput, result.StandardError);
        return result;
    }

    private void Remember(params string[] texts) => Array.ForEach(texts, _printed.Enqueue);
}
