using Tdkd.Contracts;
using Tdkd.Contracts.Release;
using Tdkd.TestSupport;

namespace Tdkd.E2E.Tests.Install;

/// <summary>Changes the stored PATH of the Windows user, so these tests run one after the other.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class InstallsPrograms
{
    public const string Name = "Installs programs";
}

/// <summary>Runs the install script of this system against releases on a local server.</summary>
[Collection(InstallsPrograms.Name)]
public sealed class InstallScriptTests : IAsyncLifetime
{
    private static readonly string AnyShell = OperatingSystem.IsWindows() ? "pwsh" : "sh";

    private readonly InstallUser _user = new();
    private readonly ThrowawayKey _key = new();
    private LocalReleases _server = null!;
    private SignedRelease _release = null!;

    public static TheoryData<string> Shells => InstallScript.Shells;

    public async ValueTask InitializeAsync()
    {
        _release = await SignedRelease.CreateAsync(_key);
        _server = await LocalReleases.StartAsync();
        _server.Offered[_release.Version] = _release;
        _server.Latest = _release.Version;
    }

    public async ValueTask DisposeAsync()
    {
        if (_server is not null)
        {
            await _server.DisposeAsync();
        }

        _key.Dispose();
        _user.Dispose();
    }

    [Theory]
    [MemberData(nameof(Shells))]
    public async Task The_newest_release_is_installed(string shell)
    {
        var result = await RunAsync(shell);

        await AssertInstalledAsync(result);
        Assert.Contains("/releases/latest", _server.Requests);
        Assert.Contains("tdkd-broker setup", result.StandardOutput);
        Assert.Contains("PATH", result.StandardOutput);
    }

    [Theory]
    [MemberData(nameof(Shells))]
    public async Task A_named_version_is_installed_without_asking_for_the_newest(string shell)
    {
        _server.Latest = "9.9.9";

        var result = await RunAsync(shell, VersionOption(_release.Version));

        await AssertInstalledAsync(result);
        Assert.DoesNotContain("/releases/latest", _server.Requests);
    }

    [Fact]
    public async Task Installing_again_replaces_the_programs_and_mentions_the_running_broker()
    {
        await RunAsync();
        await File.WriteAllTextAsync(_user.Client, "an older program", TestContext.Current.CancellationToken);

        var result = await RunAsync();

        await AssertInstalledAsync(result);
        Assert.Contains("still runs the old version", result.StandardOutput);
    }

    [Theory]
    [MemberData(nameof(Shells))]
    public async Task The_released_script_trusts_only_the_release_key(string shell)
    {
        var result = await InstallScript.Released.RunAsync(_user, _server.BaseUrl, shell, []);

        AssertRefused(result, "the signature of SHA256SUMS is not valid");
        Assert.DoesNotContain(_server.Requests, request => request.Contains("/tdkd", StringComparison.Ordinal));
    }

    [Theory]
    [MemberData(nameof(Shells))]
    public async Task Signatures_of_openssl_are_checked_like_in_the_broker(string shell)
    {
        _release.Files[ReleaseAssets.Checksums] = await ReadAsync(SignatureFixture.ChecksumsFile);
        var script = InstallScript.Trusting(await File.ReadAllTextAsync(
            SignatureFixture.PublicKeyFile, TestContext.Current.CancellationToken));

        // A valid signature leads to the next check, which fails because the programs are not the ones of the fixture.
        foreach (var valid in new[] { SignatureFixture.SignatureFile, SignatureFixture.ShortIntegerSignatureFile })
        {
            _release.Files[ReleaseAssets.Signature] = await ReadAsync(valid);
            AssertRefused(await script.RunAsync(_user, _server.BaseUrl, shell, []), $"the checksum of {SignedRelease.ClientAsset}");
        }

        _release.Files[ReleaseAssets.Signature] = await ReadAsync(SignatureFixture.OtherKeySignatureFile);
        AssertRefused(
            await script.RunAsync(_user, _server.BaseUrl, shell, []), "the signature of SHA256SUMS is not valid");
    }

    [Theory]
    [InlineData(ReleaseAssets.Checksums, 0)]
    [InlineData(ReleaseAssets.Signature, 0)]
    [InlineData(ReleaseAssets.Signature, 1)]
    [InlineData(ReleaseAssets.Signature, 40)]
    public async Task A_changed_list_or_signature_is_refused(string file, int position)
    {
        _release.Files[file][position] ^= 1;

        AssertRefused(await RunAsync(), "the signature of SHA256SUMS is not valid");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2000)]
    public async Task Something_that_is_no_signature_is_refused(int length)
    {
        _release.Files[ReleaseAssets.Signature] = new byte[length];

        // A server that sends far too much is cut off while downloading.
        AssertRefused(await RunAsync(), length > 1024 ? "could not download SHA256SUMS.sig" : "the signature of SHA256SUMS is not valid");
    }

    [Theory]
    [InlineData("client")]
    [InlineData("broker")]
    public async Task A_changed_program_is_refused(string program)
    {
        var asset = program == "client" ? SignedRelease.ClientAsset : SignedRelease.BrokerAsset;
        _release.Files[asset][^1] ^= 1;

        AssertRefused(await RunAsync(), $"the checksum of {asset} is not the one in SHA256SUMS");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_old_release_under_a_new_number_is_refused(bool asNewest)
    {
        _server.Offered["9.9.9"] = _release;
        _server.Latest = "9.9.9";

        var result = await RunAsync(options: asNewest ? [] : VersionOption("9.9.9"));

        AssertRefused(result, $"is version {_release.Version} and not 9.9.9");
    }

    [Fact]
    public async Task A_missing_release_or_file_is_reported()
    {
        AssertRefused(await RunAsync(options: VersionOption("9.9.9")), "could not download SHA256SUMS of version 9.9.9");

        _release.Files.Remove(SignedRelease.BrokerAsset);
        AssertRefused(await RunAsync(), $"could not download {SignedRelease.BrokerAsset}");

        _server.Latest = null;
        AssertRefused(await RunAsync(), "names no newest release");
    }

    [Fact]
    public async Task A_refused_release_leaves_the_installed_programs_alone()
    {
        await AssertInstalledAsync(await RunAsync());
        _release.Files[SignedRelease.BrokerAsset][^1] ^= 1;

        Assert.NotEqual(0, (await RunAsync()).ExitCode);

        Assert.Equal([_user.Client, _user.Broker], _user.InstalledFiles);
        Assert.Equal(_release.Version, await SignedRelease.ReadVersionAsync(_user.Broker));
    }

    [Theory]
    [InlineData("1.0")]
    [InlineData("latest")]
    [InlineData("v1.0.0")]
    [InlineData("1.0.0/../../x")]
    [InlineData("1.0.0 x")]
    [InlineData("1.0.0\nx")]
    public async Task Something_that_is_no_version_is_refused_before_anything_is_asked(string version)
    {
        AssertRefused(await RunAsync(options: VersionOption(version)), "the version must look like 1.0.0");
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public async Task A_script_that_was_not_downloaded_completely_does_nothing()
    {
        var script = InstallScript.Trusting(_key.PublicPem);

        // Every beginning of the last line, which starts the script, and some ends in the middle of it. The last character is
        // only the line end.
        var lastLine = script.Text.TrimEnd().LastIndexOf('\n') + 1;
        var cuts = Enumerable.Range(lastLine, script.Text.TrimEnd().Length - lastLine)
            .Concat(Enumerable.Range(1, 20).Select(part => lastLine * part / 21));
        foreach (var cut in cuts)
        {
            await script.CutAfter(cut).RunAsync(_user, _server.BaseUrl, AnyShell, []);

            Assert.True(_server.Requests.Count == 0, $"The first {cut} characters started a download");
            Assert.Empty(_user.InstalledFiles);
        }
    }

    private Task<ProcessResult> RunAsync(string? shell = null, params string[] options) =>
        InstallScript.Trusting(_key.PublicPem).RunAsync(_user, _server.BaseUrl, shell ?? AnyShell, options);

    private static string[] VersionOption(string version) =>
        [OperatingSystem.IsWindows() ? "-Version" : "--version", version];

    private async Task AssertInstalledAsync(ProcessResult result)
    {
        Assert.True(result.ExitCode == 0, $"Exit code {result.ExitCode}\n{result.StandardOutput}\n{result.StandardError}");
        Assert.Equal([_user.Client, _user.Broker], _user.InstalledFiles);
        Assert.Equal(_release.Version, await SignedRelease.ReadVersionAsync(_user.Client));
        Assert.Equal(_release.Version, await SignedRelease.ReadVersionAsync(_user.Broker));
        InstallScript.AssertSays(
            $"Installed tdkd and tdkd-broker {_release.Version} in {_user.InstallFolder}", result.StandardOutput);
    }

    private void AssertRefused(ProcessResult result, string reason)
    {
        Assert.NotEqual(0, result.ExitCode);
        InstallScript.AssertSays(reason, result.StandardError);
        Assert.Empty(_user.InstalledFiles);
    }


    private static Task<byte[]> ReadAsync(string file) => File.ReadAllBytesAsync(file, TestContext.Current.CancellationToken);
}
