using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Tdkd.Broker.Daemon;
using Tdkd.Broker.Terminal;
using Tdkd.Contracts;
using Tdkd.Contracts.Configuration;
using Tdkd.Contracts.Protocol;
using Tdkd.Contracts.Upstream;
using Tdkd.TestSupport;
using Tdkd.TestSupport.Sockets;
using Tdkd.Vault;
using Tdkd.Vault.Payload;

namespace Tdkd.Broker.Tests.Daemon;

/// <summary>A vault that lives in memory and opens with one passphrase. Every open returns a fresh payload.</summary>
internal sealed class FakeVaultStore(SentinelKey passphrase, Func<VaultPayload> createPayload) : IVaultStore
{
    public bool Exists { get; set; } = true;

    /// <summary>Highest generation "seen on this machine"; a payload below it counts as rolled back.</summary>
    public long HighestSeen { get; set; }

    public int TimesOpened { get; private set; }

    public IVaultSession Open(ReadOnlySpan<byte> typed)
    {
        if (!typed.SequenceEqual(passphrase.Bytes))
        {
            throw new VaultException(VaultError.WrongUnlockSecret, "Wrong passphrase");
        }

        TimesOpened++;
        return new Session(createPayload(), HighestSeen);
    }

    public NewVault Create(ReadOnlySpan<byte> passphrase, bool withRecovery) => throw new NotSupportedException();

    public NewVault CreateWithIdentity(bool withRecovery) => throw new NotSupportedException();

    public IVaultSession OpenWithRecovery(ReadOnlySpan<byte> recoveryKey) => throw new NotSupportedException();

    public IVaultSession OpenWithIdentity(ReadOnlySpan<byte> identity) => throw new NotSupportedException();

    private sealed class Session(VaultPayload payload, long highestSeen) : IVaultSession
    {
        public VaultPayload Payload { get; } = payload;

        public RollbackCheck CheckRollback() => new(Payload.Generation, highestSeen);

        public void Save(VaultPayload payload) => throw new NotSupportedException();

        public void ChangePassphrase(ReadOnlySpan<byte> newPassphrase) => throw new NotSupportedException();

        public void AcceptRollback() => throw new NotSupportedException();

        public void Dispose() => Payload.Dispose();
    }
}

/// <summary>A terminal that types prepared answers and keeps what was shown.</summary>
internal sealed class ScriptedTerminal(params SentinelKey[] typed) : IUserTerminal
{
    private readonly Queue<SentinelKey> _typed = new(typed);

    public List<string> Shown { get; } = [];

    /// <summary>Answer to every question; a question is an error when this is null.</summary>
    public string? Answer { get; init; }

    public string Screen => string.Join('\n', Shown);

    public byte[] ReadSecret(string prompt)
    {
        Shown.Add(prompt);
        return _typed.TryDequeue(out var next) ? next.Bytes : throw new OperationCanceledException();
    }

    public string ReadLine(string prompt)
    {
        Shown.Add(prompt);
        return Answer ?? throw new NotSupportedException();
    }

    public void WriteLine(string text) => Shown.Add(text);

    public void WriteSecretLine(ReadOnlySpan<byte> secret) => throw new NotSupportedException();

    public void Dispose()
    {
    }
}

/// <summary>A clock that moves only when a test moves it.</summary>
internal sealed class ManualClock(DateTimeOffset now) : TimeProvider
{
    private readonly List<ManualTimer> _timers = [];
    private DateTimeOffset _now = now;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override DateTimeOffset GetUtcNow() => _now;

    public override long GetTimestamp() => _now.UtcTicks;

    public void Advance(TimeSpan time)
    {
        _now += time;
        foreach (var timer in _timers.ToArray())
        {
            timer.FireIfDue(_now);
        }
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new ManualTimer(callback, state, _now + dueTime, period);
        _timers.Add(timer);
        return timer;
    }

    /// <summary>Fires at most once each time the clock is moved, also when that covers several periods.</summary>
    private sealed class ManualTimer(TimerCallback callback, object? state, DateTimeOffset due, TimeSpan period) : ITimer
    {
        private DateTimeOffset _due = due;
        private bool _done;

        public void FireIfDue(DateTimeOffset now)
        {
            if (!_done && now >= _due)
            {
                _done = period == Timeout.InfiniteTimeSpan;
                _due = now + period;
                callback(state);
            }
        }

        public bool Change(TimeSpan dueTime, TimeSpan period) => false;

        public void Dispose() => _done = true;

        public ValueTask DisposeAsync()
        {
            _done = true;
            return ValueTask.CompletedTask;
        }
    }
}

/// <summary>An address that nobody connects to, for tests of the parts behind it.</summary>
internal sealed class FakeListener : IBrokerListener
{
    public bool IsReachable { get; set; } = true;

    public void AddTo(IWebHostBuilder server, Action<ListenOptions> configure) => throw new NotSupportedException();

    public BrokerPeer? Admit(ConnectionContext connection) => throw new NotSupportedException();

    public void Release() => throw new NotSupportedException();

    public void Dispose()
    {
    }
}

/// <summary>What a client got back from the broker.</summary>
internal sealed record BrokerAnswer(int Status, IReadOnlyDictionary<string, string> Headers, string Body)
{
    /// <summary>The broker's own error code, or null when the upstream's answer was passed on.</summary>
    public string? Error => Headers.GetValueOrDefault(BrokerProtocol.ErrorHeader);

    public string Everything => $"{Status}\n{string.Join('\n', Headers.Select(header => $"{header.Key}: {header.Value}"))}\n{Body}";
}

/// <summary>One user's files in a temporary directory, and brokers unlocked there inside the test process.</summary>
internal sealed class BrokerWorld : IAsyncDisposable
{
    public const string Profile = "sample-dev";
    public const string Endpoint = "sample-gw";
    public const string Path = "/v1/systemone";

    private readonly TemporaryDirectory _directory = new();
    private readonly List<RunningTestBroker> _brokers = [];

    public BrokerWorld()
    {
        var home = _directory.PathOf("home");
        var runtime = _directory.PathOf("run");

        // The name of a pipe is the same for the whole computer, so every world needs its own.
        User = OperatingSystem.IsWindows()
            ? new UserEnvironment(
                OsFamily.Windows, home, $"sample-{Guid.NewGuid():N}", name => name == "LOCALAPPDATA" ? home : null)
            : new UserEnvironment(
                OsFamily.Linux, home, "sample", name => name == "XDG_RUNTIME_DIR" ? runtime : null);
    }

    public UserEnvironment User { get; }

    /// <summary>The same user with a folder for the socket whose path is longer than any system allows for a socket.</summary>
    public UserEnvironment UserWithLongAddress()
    {
        var runtime = _directory.PathOf("run", new string('s', 120));
        return new UserEnvironment(
            OsFamily.Linux, _directory.PathOf("home"), "sample", name => name == "XDG_RUNTIME_DIR" ? runtime : null);
    }

    public SentinelKey Passphrase { get; } = SentinelKey.Create();

    public SentinelKey Key { get; } = SentinelKey.Create();

    /// <summary>The path of the socket, or the name of the pipe on Windows.</summary>
    public string Address => BrokerAddress.ForUser(User).Location;

    /// <summary>Whether a broker, or anything else, has the address.</summary>
    public bool IsAddressTaken => LocalAddress.IsTaken(Address);

    /// <summary>Puts a program at the address that is not the broker.</summary>
    /// <param name="answer">See <see cref="RecordingListener.Start"/>.</param>
    public RecordingListener Occupy(Func<string, string?> answer)
    {
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Address)!);
        }

        return RecordingListener.Start(Address, answer);
    }

    /// <summary>
    /// Puts something at the address that reports its status like a broker and is gone as soon as it is asked to lock. It closes
    /// the connection without an answer, as a broker does whose process ends at that moment.
    /// </summary>
    /// <param name="leavesSocket">Whether the file of its Unix socket stays, as it does when the process is killed.</param>
    public RecordingListener OccupyUntilLock(bool leavesSocket = false)
    {
        RecordingListener? listener = null;
        return listener = Occupy(request =>
        {
            if (request.StartsWith("GET ", StringComparison.Ordinal))
            {
                return RecordingListener.Response(
                    "200 OK", """{"version":"1.2.3","protection":"L1","profiles":[]}""",
                    $"{BrokerProtocol.VersionHeader}: {BrokerProtocol.Version}");
            }

            // Closing the socket in an orderly way removes its file. The caller is still connected meanwhile and notices nothing.
            var aside = Address + "2";
            if (leavesSocket)
            {
                File.Move(Address, aside);
            }

            listener!.Dispose();
            if (leavesSocket)
            {
                File.Move(aside, Address);
            }

            throw new IOException("Gone");
        });
    }

    public string AuditFile => System.IO.Path.Combine(TdkdPaths.For(User).StateDirectory, FileAuditLog.FileName);

    public string AuditText => File.Exists(AuditFile) ? SharedFile.ReadAllText(AuditFile) : "";

    public IReadOnlyList<JsonElement> AuditEntries =>
        [.. AuditText.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => JsonDocument.Parse(line).RootElement)];

    public FakeVaultStore Vault(params VaultProfile[] profiles) => Vault(() => profiles);

    public FakeVaultStore Vault(Func<IEnumerable<VaultProfile>> profiles) => new(Passphrase, () =>
    {
        var payload = new VaultPayload { Generation = 1 };
        payload.Profiles.AddRange(profiles());
        return payload;
    });

    /// <summary>A profile with one declared endpoint that holds this world's key.</summary>
    public VaultProfile ProfileFor(
        string origin,
        string name = Profile,
        string? caPem = null,
        List<string>? models = null,
        BudgetLimit? budget = null,
        SentinelKey? key = null)
    {
        var profile = new VaultProfile { Name = name, DefaultBinding = Endpoint };
        profile.Bindings.Add(new VaultBinding
        {
            Name = Endpoint,
            Endpoint = new VaultEndpoint
            {
                Origin = UpstreamOrigin.Parse(origin),
                Format = WireFormat.SystemOne,
                Auth = AuthHeader.Bearer,
                CaCertificatePem = caPem,
            },
            Key = new StoredKey((key ?? Key).Bytes, "sk-sample-…0000"),
            AllowedModels = models,
            Budget = budget ?? BudgetLimit.None,
        });
        return profile;
    }

    public UnlockEnvironment Environment(FakeVaultStore vault, ScriptedTerminal terminal) => new()
    {
        User = User,
        OpenTerminal = () => terminal,
        OpenStore = _ => vault,
        VariableNames = () => OperatingSystem.IsWindows() ? ["LOCALAPPDATA", "SystemRoot"] : ["HOME", "XDG_RUNTIME_DIR"],
        SystemRoots = () => throw new TrustRootsException("No test uses the system's authorities"),
        Limits = new ForwardLimits(64 * 1024, 64 * 1024, TimeSpan.FromSeconds(10)),
        HandoverTimeout = TimeSpan.FromSeconds(10),
    };

    /// <summary>Unlocks and returns once the broker serves. Throws what unlock threw when it failed before that.</summary>
    public async Task<RunningTestBroker> UnlockAsync(
        FakeVaultStore vault,
        UnlockOptions? options = null,
        Func<UnlockEnvironment, UnlockEnvironment>? adjust = null,
        ScriptedTerminal? terminal = null)
    {
        terminal ??= new ScriptedTerminal(Passphrase);
        var serving = new TaskCompletionSource<BrokerDaemon>(TaskCreationOptions.RunContinuationsAsynchronously);
        var environment = Environment(vault, terminal) with { Serving = serving.SetResult };
        environment = adjust?.Invoke(environment) ?? environment;

        var run = Task.Run(() => UnlockFlow.RunAsync(options ?? new UnlockOptions([], false, []), environment));
        if (await Task.WhenAny(run, serving.Task) == run)
        {
            await run;
            throw new InvalidOperationException("Unlock ended without serving");
        }

        var broker = new RunningTestBroker(await serving.Task, run, terminal, Address);
        _brokers.Add(broker);
        return broker;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var broker in _brokers)
        {
            await broker.DisposeAsync();
        }

        _directory.Dispose();
    }
}

/// <summary>A broker that serves inside the test process, and a client that talks to it like any other.</summary>
internal sealed class RunningTestBroker(BrokerDaemon daemon, Task<int> run, ScriptedTerminal terminal, string address)
    : IAsyncDisposable
{
    private readonly string _address = address;
    private readonly HttpClient _client = LocalAddress.CreateClient(address);

    public BrokerDaemon Daemon { get; } = daemon;

    /// <summary>Completes with unlock's exit code when the broker has stopped.</summary>
    public Task<int> Run { get; } = run;

    public ScriptedTerminal Terminal { get; } = terminal;

    public Task<BrokerAnswer> ForwardAsync(
        string body = """{"model":"sample-1"}""",
        string profile = BrokerWorld.Profile,
        string binding = BrokerWorld.Endpoint,
        string method = "POST",
        string path = BrokerWorld.Path,
        IReadOnlyDictionary<string, string>? headers = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, BrokerProtocol.ForwardPath)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        request.Headers.TryAddWithoutValidation(BrokerProtocol.ProfileHeader, profile);
        request.Headers.TryAddWithoutValidation(BrokerProtocol.BindingHeader, binding);
        request.Headers.TryAddWithoutValidation(BrokerProtocol.UpstreamMethodHeader, method);
        request.Headers.TryAddWithoutValidation(BrokerProtocol.UpstreamPathHeader, path);
        foreach (var (name, value) in headers ?? new Dictionary<string, string>())
        {
            request.Headers.TryAddWithoutValidation(name, value);
        }

        return SendAsync(request);
    }

    public async Task<BrokerStatus> StatusAsync()
    {
        var answer = await SendAsync(new HttpRequestMessage(HttpMethod.Get, BrokerProtocol.StatusPath));
        Assert.Equal(200, answer.Status);
        return JsonSerializer.Deserialize(answer.Body, ContractsJsonContext.Default.BrokerStatus)!;
    }

    /// <summary>
    /// Over a connection of its own that is closed after the answer, as every caller of the lock does. The broker waits for that
    /// before it stops.
    /// </summary>
    public async Task<BrokerAnswer> LockAsync()
    {
        using var client = LocalAddress.CreateClient(_address);
        return await SendOverAsync(client, new HttpRequestMessage(HttpMethod.Post, BrokerProtocol.LockPath), BrokerProtocol.Version);
    }

    /// <param name="version">Protocol version to claim; null sends none.</param>
    public Task<BrokerAnswer> SendAsync(HttpRequestMessage request, string? version = BrokerProtocol.Version) =>
        SendOverAsync(_client, request, version);

    private static async Task<BrokerAnswer> SendOverAsync(HttpClient client, HttpRequestMessage request, string? version)
    {
        using (request)
        {
            if (version is not null)
            {
                request.Headers.TryAddWithoutValidation(BrokerProtocol.VersionHeader, version);
            }

            using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
            var headers = response.Headers.Concat(response.Content.Headers).ToDictionary(
                header => header.Key, header => string.Join(",", header.Value), StringComparer.OrdinalIgnoreCase);
            return new BrokerAnswer(
                (int)response.StatusCode, headers, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        }
    }

    public async ValueTask DisposeAsync()
    {
        Daemon.RequestStop("test");
        await Run;
        _client.Dispose();
    }
}
