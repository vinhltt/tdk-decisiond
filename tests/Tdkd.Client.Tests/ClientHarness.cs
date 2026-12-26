using System.Runtime.Versioning;
using System.Security.Principal;
using System.Text;
using Tdkd.Client.Platform;
using Tdkd.Client.Protection;
using Tdkd.Client.Transport;
using Tdkd.Client.Update;
using Tdkd.Contracts.Configuration;
using Tdkd.Contracts.Protocol;
using Tdkd.TestSupport;

namespace Tdkd.Client.Tests;

internal sealed record ClientResult(int ExitCode, string Output, string Error);

/// <summary>
/// Runs client commands against temporary folders. Neither the settings of the user who runs the tests nor a broker that
/// happens to run on the machine is ever touched.
/// </summary>
internal sealed class ClientHarness : IDisposable
{
    private readonly TemporaryDirectory _folder = new();

    public ClientHarness()
    {
        WorkingDirectory = Directory.CreateDirectory(_folder.PathOf("work")).FullName;
        User = new UserEnvironment(
            UserEnvironment.Current.Os, _folder.PathOf("home"), "sample", name => Variables.GetValueOrDefault(name));
        Addresses = [new BrokerAddress(ProtectionLevel.L1, BrokerTransport.UnixSocket, UserSocket)];
        Trust = new BrokerTrust(CurrentUser, serviceUser: null);
    }

    /// <summary>Windows has no such number. Any one that is not the administrator's stands for the user who runs the tests.</summary>
    public static uint CurrentUser => OperatingSystem.IsWindows() ? 1000 : new UnixSystem().UserId;

    public UserEnvironment User { get; set; }

    public Dictionary<string, string> Variables { get; } = [];
    public string WorkingDirectory { get; set; }

    /// <summary>Path of a socket, or name of a pipe on Windows.</summary>
    public string UserSocket => LocationOf("u.sock");

    public string ServiceSocket => LocationOf("s.sock");

    public IReadOnlyList<BrokerAddress> Addresses { get; set; }

    public BrokerTrust Trust { get; set; }

    /// <summary>The broker service is installed on the machine.</summary>
    public bool HasService { get; set; }

    public HostFacts Host { get; set; } = new();

    public string? NewerVersion { get; set; }

    /// <summary>Stands still, apart from the pauses, so that a test decides how long a command takes.</summary>
    public ManualClock Clock { get; } = new();

    /// <summary>Called when the client opens its standard input, which can take any time.</summary>
    public Action OnStandardInput { get; set; } = () => { };

    /// <summary>The pauses the client asked for. They end at once.</summary>
    public List<TimeSpan> Pauses { get; } = [];

    /// <summary>Called in every pause, for example to bring back a broker.</summary>
    public Func<Task> OnPause { get; set; } = () => Task.CompletedTask;

    /// <summary>Looks for the service first and then for a broker of the user, like the program.</summary>
    public void UseBothSockets() => Addresses =
    [
        new BrokerAddress(ProtectionLevel.L2, BrokerTransport.UnixSocket, ServiceSocket),
        new BrokerAddress(ProtectionLevel.L1, BrokerTransport.UnixSocket, UserSocket),
    ];

    /// <summary>
    /// Installs the broker service, which a test starts on <see cref="ServiceSocket"/>. The user who runs the tests stands for
    /// its account.
    /// </summary>
    public void UseService()
    {
        UseBothSockets();
        Trust = new BrokerTrust(CurrentUser, serviceUser: CurrentUser);
        HasService = true;
    }

    public string PathOf(params string[] parts) => _folder.PathOf(parts);

    public void WriteConfig(string json) => WriteFile(TdkdPaths.For(User).ConfigFile, json);

    public void WriteProjectFile(string json) => WriteFile(Path.Combine(WorkingDirectory, ".agents", ".tdkd.json"), json);

    public static void WriteFile(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    public ClientResult Run(params string[] args) => RunWithInput("", args);

    public ClientResult RunWithInput(string input, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exitCode = ClientCommandLine.Run(args, output, error, CreateContext(input));
        return new ClientResult(exitCode, output.ToString(), error.ToString());
    }

    public void Dispose() => _folder.Dispose();

    private ClientContext CreateContext(string input) => new()
    {
        User = User,
        CurrentDirectory = () => WorkingDirectory,
        OpenStandardInput = () =>
        {
            OnStandardInput();
            return new MemoryStream(Encoding.UTF8.GetBytes(input));
        },
        BrokerAddresses = Addresses,
        Transport = OperatingSystem.IsWindows() ? CreatePipeTransport(Trust) : new UnixSocketTransport(Trust),
        HasService = HasService,
        Host = new FixedHost(Host),
        Updates = new FixedUpdate(NewerVersion),
        Clock = Clock,
        Delay = async (pause, _) =>
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(pause, TimeSpan.Zero); // Like the delay of the program.
            Pauses.Add(pause);
            Clock.Advance(pause);
            await OnPause();
        },
    };

    /// <summary>A short file name, because the system limits the length of a socket path.</summary>
    private string LocationOf(string name) =>
        OperatingSystem.IsWindows() ? $"{Path.GetFileName(_folder.Root)}-{name}" : _folder.PathOf(name);

    /// <summary>Trusts the user who runs the tests exactly where <paramref name="trust"/> does.</summary>
    [SupportedOSPlatform("windows")]
    private static NamedPipeTransport CreatePipeTransport(BrokerTrust trust)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var self = identity.User!;
        var stranger = new SecurityIdentifier(WellKnownSidType.LocalServiceSid, null);
        return new NamedPipeTransport(
            user: trust.Accepts(ProtectionLevel.L1, CurrentUser, out _) ? self : stranger,
            service: trust.Accepts(ProtectionLevel.L2, CurrentUser, out _) ? self : stranger);
    }

    private sealed class FixedHost(HostFacts facts) : IHostInspector
    {
        public HostFacts Inspect() => facts;
    }

    private sealed class FixedUpdate(string? newer) : IUpdateCheck
    {
        public Task<string?> FindNewerVersionAsync(string currentVersion, CancellationToken cancellationToken) =>
            Task.FromResult(newer);
    }
}
