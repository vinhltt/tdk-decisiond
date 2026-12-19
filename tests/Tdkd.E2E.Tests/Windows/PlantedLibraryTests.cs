using System.Diagnostics;
using System.Runtime.Versioning;
using Tdkd.Contracts;
using Tdkd.Contracts.Configuration;
using Tdkd.Contracts.Protocol;
using Tdkd.E2E.Tests.Support;
using Tdkd.TestSupport;
using Tdkd.TestSupport.Pty;
using Tdkd.TestSupport.Upstream;

namespace Tdkd.E2E.Tests.Windows;

/// <summary>
/// The install folder belongs to the user, so another program can put libraries next to the programs. Windows looks there
/// first unless a program says otherwise.
/// </summary>
[Collection(UsesBrokerPipes.Name)]
[SupportedOSPlatform("windows")]
public sealed class PlantedLibraryTests : IDisposable
{
    /// <summary>
    /// What .NET and the C runtime use for cryptography, certificates, accounts, names and the network. A process has the
    /// first three from its start, and would still load a second copy that it finds by its path.
    /// </summary>
    private static readonly string[] Libraries =
    [
        "kernel32", "ntdll", "ucrtbase", "advapi32", "bcrypt", "bcryptprimitives", "crypt32", "cryptbase", "cryptsp", "dbghelp",
        "dnsapi", "gpapi", "httpapi", "iphlpapi", "kernel.appcore", "msasn1", "msvcrt", "mswsock", "ncrypt", "ncryptsslp",
        "normaliz", "nsi", "ntasn1", "ole32", "oleaut32", "powrprof", "profapi", "rsaenh", "schannel", "secur32", "shell32",
        "sspicli", "umpdc", "user32", "userenv", "version", "websocket", "wevtapi", "winhttp", "winmm", "wintrust", "winnsi",
        "wldp", "ws2_32", "xolehlp",
    ];

    private readonly TemporaryDirectory _folder = new();

    public PlantedLibraryTests() => Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only");

    public void Dispose() => _folder.Dispose();

    [Fact]
    public async Task The_broker_loads_nothing_that_lies_next_to_it() =>
        Assert.Empty(await LoadedByBrokerAsync(PublishedBinaries.Broker));

    [Fact]
    public async Task The_client_loads_nothing_that_lies_next_to_it() =>
        Assert.Empty(await LoadedByClientAsync(PublishedBinaries.Client));

    /// <summary>Without these two, the tests above could pass because nothing tries to load a planted library.</summary>
    [Fact]
    public async Task A_broker_without_protection_loads_them() =>
        Assert.Contains("bcrypt", await LoadedByBrokerAsync(PublishedBinaries.UnprotectedBroker));

    [Fact]
    public async Task A_client_without_protection_loads_them() =>
        Assert.NotEmpty(await LoadedByClientAsync(PublishedBinaries.UnprotectedClient));

    /// <summary>
    /// A broker that serves has loaded more than one that only opens the vault: what the pipe, the network and TLS need. The
    /// other build tells what that is, so nothing has to be guessed, and it shows that each of these could be planted.
    /// </summary>
    [Fact]
    public async Task The_unlocked_broker_loads_nothing_that_lies_next_to_it()
    {
        var unprotected = await LoadedByDaemonAsync(PublishedBinaries.UnprotectedBroker, Libraries);
        Assert.Contains("bcrypt", unprotected.Planted);
        Assert.Contains("schannel", unprotected.All);

        var released = await LoadedByDaemonAsync(PublishedBinaries.Broker, [.. Libraries.Union(unprotected.All)]);

        Assert.Empty(released.Planted);
    }

    /// <returns>The planted libraries that the daemon loaded, and every library that it has, where it lets others see that.</returns>
    private async Task<(IReadOnlyList<string> Planted, IReadOnlyList<string> All)> LoadedByDaemonAsync(
        string released, IReadOnlyList<string> libraries)
    {
        var program = CopyOf(released);
        using var authority = new TestCertificateAuthority();
        await using var upstream = await FakeUpstream.StartAsync(authority.IssueServerCertificate());
        upstream.Respond = _ => SystemOne.Noul();
        await using var user = new BrokerSandbox(program);
        var key = await user.SetUpWithEndpointAsync(upstream.Origin, user.FileWith(authority.CertificatePem));
        PlantNextTo(program, libraries);

        var daemon = await user.UnlockAsync();
        Assert.Equal(ExitCodes.Success, (await user.AskAsync()).ExitCode);
        Assert.Equal($"Bearer {key.Value}", Assert.Single(upstream.Requests).Headers["Authorization"]);

        var all = released == PublishedBinaries.Broker ? [] : LibrariesOf(daemon);
        return (FindLoaded(program), all);
    }

    private static IReadOnlyList<string> LibrariesOf(int processId)
    {
        using var process = Process.GetProcessById(processId);
        return
        [
            .. process.Modules.Cast<ProcessModule>()
                .Where(module => module.ModuleName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                .Select(module => Path.GetFileNameWithoutExtension(module.ModuleName).ToLowerInvariant()),
        ];
    }

    private async Task<IReadOnlyList<string>> LoadedByBrokerAsync(string released)
    {
        var program = CopyOf(released);
        await using var user = new BrokerSandbox(program, neverUnlocks: true);
        await user.SetUpWithEndpointAsync("http://127.0.0.1:9");
        PlantNextTo(program, Libraries);

        IReadOnlyList<string> loaded = [];
        await user.RunVaultCommandAsync(
            ["key", "compare", BrokerSandbox.Endpoint, "--profile", BrokerSandbox.Profile],
            PtyStep.TypeFromScreen("(not shown while you type): ", _ =>
            {
                loaded = FindLoaded(program);
                return "sample\n";
            }));
        return loaded;
    }

    private async Task<IReadOnlyList<string>> LoadedByClientAsync(string released)
    {
        var program = CopyOf(released);
        PlantNextTo(program, Libraries);
        await using var user = new BrokerSandbox(neverUnlocks: true);
        await using var server = new PipeServer(BrokerAddress.ForUser(UserEnvironment.Current).Location);

        var asking = user.RunAsync(program, "is", "--question", "Is this a sample?");
        await server.FirstBytes.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
        var loaded = FindLoaded(program);
        server.HangUp();
        await asking;
        return loaded;
    }

    /// <summary>Puts the program into a folder of its own, because Windows keeps files in use for a moment after a program ended.</summary>
    private string CopyOf(string program)
    {
        var folder = Directory.CreateDirectory(_folder.PathOf(Guid.NewGuid().ToString("N"))).FullName;
        var copy = Path.Combine(folder, Path.GetFileName(program));
        File.Copy(program, copy);
        return copy;
    }

    private static void PlantNextTo(string program, IReadOnlyList<string> libraries)
    {
        foreach (var library in libraries)
        {
            var original = Path.Combine(Environment.SystemDirectory, $"{library}.dll");
            if (File.Exists(original))
            {
                File.Copy(original, Path.Combine(Path.GetDirectoryName(program)!, $"{library}.dll"));
            }
        }
    }

    /// <summary>Windows refuses to delete a library that a process uses, so whatever is left after the attempt was loaded.</summary>
    private static IReadOnlyList<string> FindLoaded(string program)
    {
        var loaded = new List<string>();
        var planted = Directory.GetFiles(Path.GetDirectoryName(program)!, "*.dll");
        Assert.NotEmpty(planted);
        foreach (var library in planted)
        {
            try
            {
                File.Delete(library);
            }
            catch (UnauthorizedAccessException)
            {
                loaded.Add(Path.GetFileNameWithoutExtension(library));
            }
        }

        return loaded;
    }
}
