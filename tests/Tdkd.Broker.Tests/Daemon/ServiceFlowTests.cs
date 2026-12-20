using System.Runtime.Versioning;
using System.Text.Json;
using Tdkd.Broker.Commands;
using Tdkd.Broker.Daemon;
using Tdkd.Broker.KeySources;
using Tdkd.Broker.Platform;
using Tdkd.Contracts;
using Tdkd.Contracts.Configuration;
using Tdkd.Contracts.Protocol;
using Tdkd.TestSupport;
using Tdkd.TestSupport.Upstream;
using Tdkd.Vault;
using Tdkd.Vault.Payload;

namespace Tdkd.Broker.Tests.Daemon;

/// <summary>The service inside the test process: real vault, real socket, and a system that only pretends to start it.</summary>
[UnsupportedOSPlatform("windows")]
public sealed class ServiceFlowTests : IAsyncDisposable
{
    private readonly ServiceWorld _world = new();

    public ServiceFlowTests() => Assert.SkipWhen(OperatingSystem.IsWindows(), "The service exists only on Unix yet");

    public ValueTask DisposeAsync() => _world.DisposeAsync();

    [Fact]
    public async Task The_service_serves_every_profile_without_a_question_and_without_a_time_limit()
    {
        await using var upstream = await FakeUpstream.StartAsync();
        _world.CreateVault(_world.ProfileFor(upstream.Origin), _world.ProfileFor(upstream.Origin, "sample-work"));

        var service = await _world.StartAsync();
        var status = await service.StatusAsync();
        var forwarded = await service.ForwardAsync(profile: "sample-work");

        Assert.Equal((ProtectionLevel.L2, null), (status.Protection, status.ExpiresAt));
        Assert.Equal([BrokerWorld.Profile, "sample-work"], status.Profiles.Select(profile => profile.Name));
        Assert.Equal(200, forwarded.Status);
        Assert.Equal($"Bearer {_world.Key.Value}", Assert.Single(upstream.Requests).Headers["Authorization"]);
        Assert.True(_world.Runtime.IsServing);
    }

    [Fact]
    public async Task A_client_cannot_lock_the_service()
    {
        await using var upstream = await FakeUpstream.StartAsync();
        _world.CreateVault(_world.ProfileFor(upstream.Origin));
        var service = await _world.StartAsync();

        var refused = await service.LockAsync();

        Assert.Equal((403, BrokerErrorCodes.LockNotAllowed), (refused.Status, refused.Error));
        Assert.False(service.Run.IsCompleted);
        Assert.Equal(200, (await service.ForwardAsync()).Status);
    }

    /// <summary>It would not start again by itself after it stopped in good order, and nobody could unlock it.</summary>
    [Fact]
    public async Task The_service_goes_on_without_its_socket()
    {
        _world.CreateVault(_world.ProfileFor("http://127.0.0.1:9"));
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 17, 8, 0, 0, TimeSpan.Zero));
        _world.Clock = clock;
        var service = await _world.StartAsync();

        File.Delete(_world.Runtime.SocketPath);
        for (var check = 0; check < 10; check++)
        {
            clock.Advance(DaemonPolicy.UserReachabilityCheck);
        }

        // Only this stop counts. One that the lost socket had caused before would be the reason instead.
        _world.Runtime.Stop!();
        await service.Run.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Contains("\"error\":\"signal\"", File.ReadAllText(_world.AuditFile));
    }

    [Fact]
    public async Task The_system_can_stop_the_service()
    {
        _world.CreateVault(_world.ProfileFor("http://127.0.0.1:9"));
        var service = await _world.StartAsync();

        _world.Runtime.Stop!();

        Assert.Equal(ExitCodes.Success, await service.Run);
        Assert.False(File.Exists(_world.Runtime.SocketPath));
    }

    [Fact]
    public async Task Somebody_who_is_not_on_the_list_gets_no_answer()
    {
        _world.CreateVault(_world.ProfileFor("http://127.0.0.1:9"));
        _world.Runtime.AdmitsThisUser = false;
        var service = await _world.StartAsync();

        await Assert.ThrowsAsync<HttpRequestException>(service.StatusAsync);
    }

    [Fact]
    public async Task The_used_budget_survives_a_restart()
    {
        await using var upstream = await FakeUpstream.StartAsync();
        _world.CreateVault(_world.ProfileFor(upstream.Origin, budget: new BudgetLimit(1, null)));
        await using (var first = await _world.StartAsync())
        {
            Assert.Equal(200, (await first.ForwardAsync()).Status);
        }

        var second = await _world.StartAsync();
        var refused = await second.ForwardAsync();

        Assert.Equal(BrokerErrorCodes.BudgetExhausted, refused.Error);
        Assert.Single(upstream.Requests);
    }

    [Fact]
    public async Task A_request_that_cannot_be_counted_is_not_sent()
    {
        Assert.SkipWhen(Environment.IsPrivilegedProcess, "File modes do not stop this user");
        await using var upstream = await FakeUpstream.StartAsync();
        _world.CreateVault(_world.ProfileFor(upstream.Origin));
        var service = await _world.StartAsync();
        File.SetUnixFileMode(_world.Runtime.Paths.DataDirectory, UnixFileMode.UserRead | UnixFileMode.UserExecute);

        var refused = await service.ForwardAsync();

        File.SetUnixFileMode(
            _world.Runtime.Paths.DataDirectory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Assert.Equal(BrokerErrorCodes.InternalError, refused.Error);
        Assert.Empty(upstream.Requests);
        Assert.Contains(
            "internal_error", File.ReadLines(Path.Combine(_world.Runtime.Paths.DataDirectory, FileAuditLog.FileName)).Last());
        Assert.Equal(200, (await service.ForwardAsync()).Status);
    }

    [Fact]
    public async Task An_empty_vault_serves_nobody_but_runs()
    {
        _world.CreateVault();

        var service = await _world.StartAsync();

        Assert.Empty((await service.StatusAsync()).Profiles);
    }

    [Fact]
    public async Task A_damaged_budget_file_keeps_the_service_from_starting()
    {
        _world.CreateVault(_world.ProfileFor("http://127.0.0.1:9"));
        File.WriteAllText(Path.Combine(_world.Runtime.Paths.DataDirectory, FileBudgetLedger.FileName), "sample");

        var refused = await Assert.ThrowsAsync<BudgetLedgerException>(_world.StartAsync);

        Assert.Equal((ExitCodes.InternalError, refused.Message), BrokerFailure.Describe(refused));
        Assert.False(_world.Runtime.IsServing);
        Assert.False(File.Exists(_world.Runtime.SocketPath));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Keys_from_outside_the_vault_are_refused(bool fromVariable)
    {
        var profile = _world.ProfileFor("http://127.0.0.1:9");
        profile.Bindings[0].Key = fromVariable
            ? new EnvironmentKey("SAMPLE_KEY")
            : new HelperKey { FileName = "/bin/true", Sha256 = new string('0', 64), Arguments = [], PassedVariables = [] };
        _world.CreateVault(profile);

        var refused = await Assert.ThrowsAsync<KeySourceException>(_world.StartAsync);

        Assert.Equal(ExitCodes.KeySourceRejected, BrokerFailure.Describe(refused).ExitCode);
    }

    [Fact]
    public async Task An_older_vault_is_refused()
    {
        _world.CreateVault(_world.ProfileFor("http://127.0.0.1:9"));
        var vault = Path.Combine(_world.Runtime.Paths.DataDirectory, VaultStore.FileName);
        var older = File.ReadAllBytes(vault);
        _world.Change(payload => payload.Profiles.Add(_world.ProfileFor("http://127.0.0.1:9", "sample-work")));
        File.WriteAllBytes(vault, older);

        var refused = await Assert.ThrowsAsync<VaultException>(_world.StartAsync);

        Assert.Equal(VaultError.RolledBack, refused.Error);
        Assert.Contains(ServicePlatform.AdministratorCommand("vault accept-rollback --service"), refused.Message);
    }

    [Fact]
    public async Task Without_a_vault_the_service_says_how_to_get_one()
    {
        var refused = await Assert.ThrowsAsync<VaultException>(_world.StartAsync);

        Assert.Contains(ServicePlatform.AdministratorCommand("provision"), refused.Message);
    }

    [Fact]
    public async Task A_process_that_the_system_did_not_start_opens_nothing()
    {
        _world.CreateVault(_world.ProfileFor("http://127.0.0.1:9"));
        _world.Runtime.Refusal = new CommandException("sample refusal", ExitCodes.UnsafeEnvironment);

        await Assert.ThrowsAsync<CommandException>(_world.StartAsync);

        Assert.False(_world.Runtime.IdentityWasRead);
    }

    /// <summary>What the system provides, with every folder in a temporary directory.</summary>
    private sealed class FakeServiceRuntime(string directory) : IServiceRuntime
    {
        public byte[] StoredIdentity { get; set; } = [];

        public bool AdmitsThisUser { get; set; } = true;

        public CommandException? Refusal { get; set; }

        public bool IdentityWasRead { get; private set; }

        public bool IsServing { get; private set; }

        public Action? Stop { get; private set; }

        public string SocketPath => Path.Combine(Paths.RuntimeDirectory, "broker.sock");

        public ServicePaths Paths { get; } = new(
            Path.Combine(directory, "settings"), Path.Combine(directory, "data"), Path.Combine(directory, "run"));

        public IIdentitySource Identity => new ServiceIdentitySource(() =>
        {
            IdentityWasRead = true;
            return [.. StoredIdentity];
        });

        public void RequireServiceProcess()
        {
            if (Refusal is not null)
            {
                throw Refusal;
            }
        }

        public IBrokerListener Listen() =>
            new UnixSocketListener(BrokerSocket.Bind(SocketPath), SocketPath, account => AdmitsThisUser && account == SocketPeer.OwnAccount);

        public void ReportServing(Action stop)
        {
            IsServing = true;
            Stop = stop;
        }
    }

    private sealed class ServiceWorld : IAsyncDisposable
    {
        private readonly TemporaryDirectory _directory = new();
        private readonly BrokerWorld _samples = new();
        private readonly List<RunningTestBroker> _running = [];

        public ServiceWorld() => Runtime = new FakeServiceRuntime(_directory.Root);

        public FakeServiceRuntime Runtime { get; }

        public SentinelKey Key => _samples.Key;

        public TimeProvider Clock { get; set; } = TimeProvider.System;

        public string AuditFile => Path.Combine(Runtime.Paths.DataDirectory, FileAuditLog.FileName);

        public VaultProfile ProfileFor(string origin, string name = BrokerWorld.Profile, BudgetLimit? budget = null) =>
            _samples.ProfileFor(origin, name, budget: budget);

        public void CreateVault(params VaultProfile[] profiles)
        {
            using var created = LocalVault.ForService(Runtime.Paths).CreateWithIdentity(withRecovery: false);
            created.Session.Payload.Profiles.AddRange(profiles);
            created.Session.Save(created.Session.Payload);
            Runtime.StoredIdentity = [.. created.Identity!];
        }

        public void Change(Action<VaultPayload> change)
        {
            using var session = LocalVault.ForService(Runtime.Paths).OpenWithIdentity(Runtime.StoredIdentity);
            change(session.Payload);
            session.Save(session.Payload);
        }

        public async Task<RunningTestBroker> StartAsync()
        {
            var serving = new TaskCompletionSource<BrokerDaemon>(TaskCreationOptions.RunContinuationsAsynchronously);
            var environment = new ServiceEnvironment
            {
                Runtime = Runtime,
                OpenStore = () => LocalVault.ForService(Runtime.Paths),
                SystemRoots = () => throw new TrustRootsException("No test uses the system's authorities"),
                Limits = new ForwardLimits(64 * 1024, 64 * 1024, TimeSpan.FromSeconds(10)),
                Serving = serving.SetResult,
                Clock = Clock,
            };
            var run = Task.Run(() => ServiceFlow.RunAsync(environment));
            if (await Task.WhenAny(run, serving.Task) == run)
            {
                await run;
                throw new InvalidOperationException("The service ended without serving");
            }

            var broker = new RunningTestBroker(await serving.Task, run, new ScriptedTerminal(), Runtime.SocketPath);
            _running.Add(broker);
            return broker;
        }

        public async ValueTask DisposeAsync()
        {
            foreach (var broker in _running)
            {
                await broker.DisposeAsync();
            }

            await _samples.DisposeAsync();
            _directory.Dispose();
        }
    }
}
