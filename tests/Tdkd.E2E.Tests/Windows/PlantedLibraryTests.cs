using System.Runtime.Versioning;
using Tdkd.Contracts.Configuration;
using Tdkd.Contracts.Protocol;
using Tdkd.E2E.Tests.Support;
using Tdkd.TestSupport;
using Tdkd.TestSupport.Pty;

namespace Tdkd.E2E.Tests.Windows;

/// <summary>
/// The install folder belongs to the user, so another program can put libraries next to the programs. Windows looks there
/// first unless a program says otherwise.
/// </summary>
[Collection(UsesBrokerPipes.Name)]
[SupportedOSPlatform("windows")]
public sealed class PlantedLibraryTests : IDisposable
{
    /// <summary>What .NET and the C runtime use for cryptography, certificates, accounts, names and the network.</summary>
    private static readonly string[] Libraries =
    [
        "advapi32", "bcrypt", "bcryptprimitives", "crypt32", "cryptbase", "cryptsp", "dbghelp", "dnsapi", "gpapi", "iphlpapi",
        "kernel.appcore", "msasn1", "msvcrt", "mswsock", "ncrypt", "ncryptsslp", "normaliz", "nsi", "ntasn1", "ole32", "oleaut32",
        "powrprof", "profapi", "rsaenh", "schannel", "secur32", "shell32", "sspicli", "umpdc", "user32", "userenv", "version",
        "winhttp", "winmm", "wintrust", "winnsi", "wldp", "ws2_32",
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

    private async Task<IReadOnlyList<string>> LoadedByBrokerAsync(string released)
    {
        var program = CopyOf(released);
        await using var user = new BrokerSandbox(program, neverUnlocks: true);
        await user.SetUpWithEndpointAsync("http://127.0.0.1:9");
        Plant();

        IReadOnlyList<string> loaded = [];
        await user.RunVaultCommandAsync(
            ["key", "compare", BrokerSandbox.Endpoint, "--profile", BrokerSandbox.Profile],
            PtyStep.TypeFromScreen("(not shown while you type): ", _ =>
            {
                loaded = FindLoaded();
                return "sample\n";
            }));
        return loaded;
    }

    private async Task<IReadOnlyList<string>> LoadedByClientAsync(string released)
    {
        var program = CopyOf(released);
        Plant();
        await using var user = new BrokerSandbox(neverUnlocks: true);
        await using var server = new PipeServer(BrokerAddress.ForUser(UserEnvironment.Current).Location);

        var asking = user.RunAsync(program, "is", "--question", "Is this a sample?");
        await server.FirstBytes.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
        var loaded = FindLoaded();
        server.HangUp();
        await asking;
        return loaded;
    }

    private string CopyOf(string program)
    {
        var copy = _folder.PathOf(Path.GetFileName(program));
        File.Copy(program, copy);
        return copy;
    }

    private void Plant()
    {
        foreach (var library in Libraries)
        {
            var original = Path.Combine(Environment.SystemDirectory, $"{library}.dll");
            if (File.Exists(original))
            {
                File.Copy(original, _folder.PathOf($"{library}.dll"));
            }
        }
    }

    /// <summary>Windows refuses to delete a library that a process uses, so whatever is left after the attempt was loaded.</summary>
    private IReadOnlyList<string> FindLoaded()
    {
        var loaded = new List<string>();
        var planted = Directory.GetFiles(_folder.Root, "*.dll");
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
