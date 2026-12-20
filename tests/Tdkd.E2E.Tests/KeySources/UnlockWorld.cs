using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Text;
using Tdkd.Contracts;
using Tdkd.Contracts.Configuration;
using Tdkd.Contracts.Protocol;
using Tdkd.Contracts.Upstream;
using Tdkd.TestSupport;
using Tdkd.TestSupport.Pty;
using Tdkd.TestSupport.Upstream;
using Tdkd.Vault;
using Tdkd.Vault.Payload;

namespace Tdkd.E2E.Tests.KeySources;

/// <summary>
/// One user with a vault on disk, a provider that records what it receives, and a published broker that is unlocked from a
/// real terminal.
/// </summary>
[UnsupportedOSPlatform("windows")]
internal sealed class UnlockWorld : IAsyncDisposable
{
    public const string Prompt = "Vault passphrase: ";

    private const string ControlFolderVariable = "TDKD_CONTROL_BIN_DIR";
    private const string UpstreamPath = "/v1/systemone";

    /// <summary>For an unlock that gets its passphrase at once.</summary>
    private static readonly TimeSpan UnlockLimit = TimeSpan.FromSeconds(40);

    private readonly string _broker;
    private readonly string _passphraseFile;
    private readonly UserEnvironment _user;
    private readonly Dictionary<string, string?> _environment;
    private readonly List<VaultProfile> _profiles = [];
    private readonly List<int> _daemons = [];

    private UnlockWorld(string broker, FakeUpstream upstream)
    {
        _broker = broker;
        Upstream = upstream;
        _passphraseFile = Passphrase.WriteTo(Directory);
        _environment = new Dictionary<string, string?>
        {
            ["HOME"] = Directory.PathOf("home"),
            ["XDG_DATA_HOME"] = Directory.PathOf("data"),
            ["XDG_STATE_HOME"] = Directory.PathOf("state"),
            ["XDG_CONFIG_HOME"] = Directory.PathOf("config"),
            ["XDG_RUNTIME_DIR"] = Directory.PathOf("run"),
        };
        _user = new UserEnvironment(
            UserEnvironment.Current.Os, Directory.PathOf("home"), "sample", name => _environment.GetValueOrDefault(name));
    }

    public TemporaryDirectory Directory { get; } = new();

    public FakeUpstream Upstream { get; }

    public SentinelKey Passphrase { get; } = SentinelKey.Create();

    /// <summary>In the command line of every broker this world starts, and of no other process.</summary>
    public string Profile { get; } = $"sample-{Guid.NewGuid():N}";

    public string SocketPath => BrokerAddress.ForUser(_user).Location;

    /// <summary>Skips the test on Windows and without the published programs.</summary>
    public static async Task<UnlockWorld> CreateAsync()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "On Windows, keys come only from the vault, which has its own test");
        return new UnlockWorld(PublishedBinaries.Broker, await FakeUpstream.StartAsync());
    }

    /// <summary>
    /// The same with the broker of the SecurityControl configuration. Its memory and environment can be read, so a test sees
    /// what is in them, and not only that the kernel refuses to show them.
    /// </summary>
    public static async Task<UnlockWorld> CreateWithoutProtectionAsync()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "On Windows, keys come only from the vault, which has its own test");
        var folder = System.Environment.GetEnvironmentVariable(ControlFolderVariable);
        Assert.SkipWhen(
            string.IsNullOrEmpty(folder), $"Set {ControlFolderVariable} to a folder with a broker of the SecurityControl configuration");

        var broker = Path.Combine(Path.GetFullPath(folder!, RepositoryRoot.PathOf()), "tdkd-broker");
        Assert.True(File.Exists(broker), $"{ControlFolderVariable} has no tdkd-broker");
        return new UnlockWorld(broker, await FakeUpstream.StartAsync());
    }

    /// <summary>Writes a vault whose only profile has one endpoint for each key, named <c>sample-1</c> and so on.</summary>
    public void CreateVault(params VaultKey[] keys)
    {
        var profile = new VaultProfile { Name = Profile, DefaultBinding = "sample-1" };
        profile.Bindings.AddRange(keys.Select((key, index) => new VaultBinding
        {
            Name = $"sample-{index + 1}",
            Endpoint = new VaultEndpoint
            {
                Origin = UpstreamOrigin.Parse(Upstream.Origin),
                Format = WireFormat.SystemOne,
                Auth = AuthHeader.Bearer,
            },
            Key = key,
        }));

        var paths = TdkdPaths.For(_user);
        using var vault = new VaultStore(paths.DataDirectory, paths.StateDirectory).Create(Passphrase.Bytes, withRecovery: false);
        var payload = new VaultPayload();
        payload.Profiles.Add(profile);
        vault.Session.Save(payload);
    }

    /// <summary>Runs unlock in a terminal and types the passphrase. Returns when the shell would get its prompt back.</summary>
    public Task<PtyResult> UnlockAsync(IReadOnlyDictionary<string, string?> variables, params string[] options) =>
        RunAsync([_broker, .. UnlockArguments(options)], variables, UnlockLimit, PtyStep.TypeFile(Prompt, _passphraseFile));

    /// <summary>The same through a shell, where <c>"$@"</c> stands for the unlock command.</summary>
    public Task<PtyResult> UnlockFromShellAsync(
        string script, IReadOnlyDictionary<string, string?> variables, params string[] options) =>
        RunAsync(
            ["/bin/sh", "-c", script, "sh", _broker, .. UnlockArguments(options)],
            variables,
            UnlockLimit,
            PtyStep.TypeFile(Prompt, _passphraseFile));

    /// <summary>
    /// Runs unlock until it asks for the passphrase, and leaves it waiting there for the test to end it. To search the memory of
    /// two processes in the meantime took up to a minute on a very busy machine, so the limit is far above that.
    /// </summary>
    /// <returns>What completes when something has ended unlock.</returns>
    public async Task<Task<PtyResult>> StartUnlockAsync(IReadOnlyDictionary<string, string?> variables, params string[] options)
    {
        var asked = new TaskCompletionSource();
        var typeNothing = PtyStep.TypeFromScreen(Prompt, _ =>
        {
            asked.SetResult();
            return "";
        });
        var unlocking = RunAsync([_broker, .. UnlockArguments(options)], variables, TimeSpan.FromMinutes(5), typeNothing);
        if (await Task.WhenAny(asked.Task, unlocking) == unlocking)
        {
            var ended = await unlocking;
            Assert.Fail($"Unlock ended with {ended.ExitCode} before it asked for the passphrase: {ended.StandardError}");
        }

        return unlocking;
    }

    /// <summary>The launcher that the user started, and the process that asks for the passphrase and becomes the daemon.</summary>
    public async Task<(int Launcher, int Daemon)> FindUnlockingAsync()
    {
        var processes = await ProcessProbe.WaitForAsync(_broker, Profile, count: 2);
        return ProcessProbe.ParentOf(processes[0]) == processes[1]
            ? (processes[1], processes[0])
            : (processes[0], processes[1]);
    }

    /// <summary>The only broker process that is left once unlock has returned.</summary>
    public async Task<int> FindDaemonAsync()
    {
        var daemon = Assert.Single(await ProcessProbe.WaitForAsync(_broker, Profile, count: 1));
        _daemons.Add(daemon);
        return daemon;
    }

    public IReadOnlyList<int> FindBrokers() => ProcessProbe.FindByArgument(_broker, Profile);

    /// <summary>Sends a request through the broker and returns the authentication header the provider received.</summary>
    public async Task<string?> ForwardAsync(string binding)
    {
        using var client = new HttpClient(new SocketsHttpHandler
        {
            UseProxy = false,
            ConnectCallback = async (_, cancellationToken) =>
            {
                var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                await socket.ConnectAsync(new UnixDomainSocketEndPoint(SocketPath), cancellationToken);
                return new NetworkStream(socket, ownsSocket: true);
            },
        });
        using var request = new HttpRequestMessage(HttpMethod.Post, $"http://tdkd-broker{BrokerProtocol.ForwardPath}")
        {
            Content = new StringContent("""{"model":"sample-1"}""", Encoding.UTF8, "application/json"),
        };
        request.Headers.Add(BrokerProtocol.VersionHeader, BrokerProtocol.Version);
        request.Headers.Add(BrokerProtocol.ProfileHeader, Profile);
        request.Headers.Add(BrokerProtocol.BindingHeader, binding);
        request.Headers.Add(BrokerProtocol.UpstreamMethodHeader, "POST");
        request.Headers.Add(BrokerProtocol.UpstreamPathHeader, UpstreamPath);

        var before = Upstream.Requests.Count;
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(200, (int)response.StatusCode);
        return Upstream.Requests.Skip(before).Single().Headers.GetValueOrDefault("Authorization");
    }

    /// <summary>What <c>tdkd status</c> shows an agent.</summary>
    public async Task<string> StatusAsync()
    {
        var result = await ProcessRunner.RunAsync(PublishedBinaries.Client, ["status"], new ProcessOptions { Environment = _environment });
        Assert.Equal(ExitCodes.Success, result.ExitCode);
        return result.StandardOutput;
    }

    /// <summary>Everything the broker wrote into the user's directories.</summary>
    public string ReadWrittenFiles() => string.Join('\n', new[] { "data", "state", "config", "run", "home" }
        .Select(folder => Directory.PathOf(folder))
        .Where(System.IO.Directory.Exists)
        .SelectMany(folder => System.IO.Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
        .Where(file => file != SocketPath)
        .Select(File.ReadAllText));

    public async Task LockAsync()
    {
        var result = await NoControllingTerminal.RunAsync(_broker, ["lock"], new ProcessOptions { Environment = _environment });
        Assert.Equal(ExitCodes.Success, result.ExitCode);
    }

    public async ValueTask DisposeAsync()
    {
        if (File.Exists(SocketPath))
        {
            await LockAsync();
        }

        foreach (var daemon in _daemons)
        {
            Assert.True(await ProcessProbe.HasEndedAsync(daemon), "The broker still runs after it was locked");
            ProcessProbe.Collect(daemon);
        }

        await Upstream.DisposeAsync();
        Directory.Dispose();
    }

    private string[] UnlockArguments(string[] options) => ["unlock", "--profile", Profile, .. options];

    private Task<PtyResult> RunAsync(
        string[] command, IReadOnlyDictionary<string, string?> variables, TimeSpan limit, params PtyStep[] steps) =>
        PtyHarness.RunAsync(new PtyCommand(command[0], command[1..])
        {
            Environment = _environment.Concat(variables).ToDictionary(),
            Steps = steps,
            RedirectStandardStreams = true,
            Timeout = limit,
        });
}
