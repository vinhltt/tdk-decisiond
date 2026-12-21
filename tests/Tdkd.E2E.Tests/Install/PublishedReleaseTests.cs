using Tdkd.Contracts;
using Tdkd.TestSupport;
using Tdkd.TestSupport.Pty;

namespace Tdkd.E2E.Tests.Install;

/// <summary>Installs and updates from the release on GitHub, the way a user does it.</summary>
[Collection(InstallsPrograms.Name)]
public sealed class PublishedReleaseTests : IAsyncLifetime
{
    private const string Releases = "https://github.com/vinhltt/tdk-decisions/releases";

    private readonly InstallUser _user = new();
    private string _newest = null!;

    public static TheoryData<string> Shells => InstallScript.Shells;

    public async ValueTask InitializeAsync()
    {
        InstallSmoke.RequirePublishedRelease();
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
        using var response = await http.GetAsync($"{Releases}/latest");
        var page = response.Headers.Location?.OriginalString ?? "";
        Assert.StartsWith($"{Releases}/tag/v", page);
        _newest = page[$"{Releases}/tag/v".Length..];
    }

    public ValueTask DisposeAsync()
    {
        _user.Dispose();
        return ValueTask.CompletedTask;
    }

    [Theory]
    [MemberData(nameof(Shells))]
    public async Task The_newest_release_is_installed_by_its_own_script(string shell)
    {
        await InstallAsync("latest/download", shell);

        await AssertInstalledAsync();
    }

    [Theory]
    [MemberData(nameof(Shells))]
    public async Task A_named_version_is_installed(string shell)
    {
        await InstallAsync(
            $"download/v{_newest}", shell, OperatingSystem.IsWindows() ? "-Version" : "--version", _newest);

        await AssertInstalledAsync();
    }

    /// <summary>The folders of the user, so that what the programs write stays in the temporary one.</summary>
    private Dictionary<string, string?> UserFolders => new()
    {
        [OperatingSystem.IsWindows() ? "LOCALAPPDATA" : "HOME"] = _user.Home,
        ["XDG_STATE_HOME"] = null,
    };

    [Fact]
    public async Task Update_needs_a_terminal_and_replaces_both_programs_in_one()
    {
        Assert.SkipUnless(PtyHarness.IsSupported, "No terminal harness on this system");
        await InstallAsync("latest/download", InstallScript.Shells.First().Data);
        var environment = UserFolders;

        var refused = await NoControllingTerminal.RunAsync(
            _user.Broker, ["update"], new ProcessOptions { Environment = environment });
        var current = await PtyHarness.RunAsync(new PtyCommand(_user.Broker, ["update"]) { Environment = environment });
        await File.AppendAllTextAsync(_user.Client, "changed", TestContext.Current.CancellationToken);
        var forced = await PtyHarness.RunAsync(new PtyCommand(_user.Broker, ["update", "--version", _newest, "--force"])
        {
            Environment = environment,
            Timeout = TimeSpan.FromMinutes(5),
        });

        Assert.Equal(ExitCodes.NoTerminal, refused.ExitCode);
        Assert.Equal(ExitCodes.Success, current.ExitCode);
        Assert.Contains("already installed", current.Screen);
        Assert.Equal(ExitCodes.Success, forced.ExitCode);
        Assert.Contains("tdkd-broker unlock", forced.Screen);
        await AssertInstalledAsync(replacedRunningBroker: true);
        Assert.DoesNotContain("changed", (await File.ReadAllTextAsync(_user.Client, TestContext.Current.CancellationToken))[^20..]);
    }

    [Fact]
    public async Task Status_finds_that_the_newest_release_is_installed()
    {
        await InstallAsync("latest/download", InstallScript.Shells.First().Data);

        var result = await ProcessRunner.RunAsync(_user.Client, ["status"], new ProcessOptions { Environment = UserFolders });

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.DoesNotContain("update:", result.StandardOutput);
        var cache = Assert.Single(Directory.EnumerateFiles(_user.Home, "newest-release", SearchOption.AllDirectories));
        Assert.Equal($"v{_newest}", await File.ReadAllTextAsync(cache, TestContext.Current.CancellationToken));
    }

    private async Task InstallAsync(string folder, string shell, params string[] options)
    {
        using var http = new HttpClient();
        var name = OperatingSystem.IsWindows() ? "install.ps1" : "install.sh";
        var script = InstallScript.Downloaded(await http.GetStringAsync($"{Releases}/{folder}/{name}"));

        var result = await script.RunAsync(_user, baseUrl: null, shell, options);

        Assert.True(result.ExitCode == 0, $"Exit code {result.ExitCode}\n{result.StandardOutput}\n{result.StandardError}");
    }

    /// <param name="replacedRunningBroker">
    /// The broker replaced itself while it ran. Windows lets a running program be renamed but not deleted, so there the old
    /// broker may stay under another name until the next update removes it.
    /// </param>
    private async Task AssertInstalledAsync(bool replacedRunningBroker = false)
    {
        var installed = _user.InstalledFiles;
        Assert.Equal([_user.Client, _user.Broker], installed.Take(2));
        Assert.All(
            installed.Skip(2),
            leftover => Assert.True(
                replacedRunningBroker && OperatingSystem.IsWindows() && leftover.StartsWith($"{_user.Broker}.old-", StringComparison.Ordinal),
                $"Left in the install folder: {leftover}"));
        Assert.Equal(_newest, await SignedRelease.ReadVersionAsync(_user.Client));
        Assert.Equal(_newest, await SignedRelease.ReadVersionAsync(_user.Broker));
    }
}
