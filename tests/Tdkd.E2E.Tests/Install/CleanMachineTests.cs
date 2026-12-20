using Tdkd.TestSupport;

namespace Tdkd.E2E.Tests.Install;

/// <summary>Installs in containers of other distributions, which have nothing but what the first command adds.</summary>
public sealed class CleanMachineTests : IAsyncLifetime
{
    private const string Alpine = "docker.io/library/alpine:3";
    private const string Debian = "docker.io/library/debian:12";
    private const string Ubuntu = "docker.io/library/ubuntu:24.04";

    private const string AptInstall =
        "{ apt-get update -qq && apt-get install -y -qq --no-install-recommends curl openssl ca-certificates; } >/dev/null 2>&1";

    private readonly TemporaryDirectory _directory = new();
    private readonly ThrowawayKey _key = new();
    private LocalReleases _server = null!;
    private SignedRelease _release = null!;

    public async ValueTask InitializeAsync()
    {
        InstallSmoke.RequireContainers();
        _release = await SignedRelease.CreateAsync(_key);
        _server = await LocalReleases.StartAsync();
        _server.Offered[_release.Version] = _release;
        _server.Latest = _release.Version;
        await File.WriteAllTextAsync(_directory.PathOf("install.sh"), InstallScript.Trusting(_key.PublicPem).Text);
    }

    public async ValueTask DisposeAsync()
    {
        if (_server is not null)
        {
            await _server.DisposeAsync();
        }

        _key.Dispose();
        _directory.Dispose();
    }

    [Theory]
    [InlineData(Ubuntu, AptInstall)]
    [InlineData(Debian, AptInstall)]
    [InlineData(Alpine, "apk add -q curl openssl")]
    public async Task Both_programs_run_after_installing_for_the_user_and_for_the_system(string image, string prepare)
    {
        var result = await RunAsync(
            image,
            $"{prepare} && sh /script/install.sh && sh /script/install.sh --system && "
            + "for folder in ~/.local/bin /usr/local/bin; do "
            + "ls -A $folder && $folder/tdkd --version && $folder/tdkd-broker --version || exit 1; done");

        Assert.True(result.ExitCode == 0, $"{result.StandardOutput}\n{result.StandardError}");
        string[] folder = ["tdkd", "tdkd-broker", _release.Version, _release.Version];
        Assert.Equal([.. folder, .. folder], result.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries)[^8..]);
    }

    [Fact]
    public async Task Without_openssl_nothing_is_installed()
    {
        var result = await RunAsync(Alpine, "apk add -q curl && sh /script/install.sh; echo $?; ls -A ~");

        Assert.Equal("1", result.StandardOutput.Trim());
        Assert.Contains("this script needs: openssl.", result.StandardError);
        Assert.Empty(_server.Requests);
    }

    [Theory]
    [InlineData("chown nobody /usr/local/bin", "does not belong to root")]
    [InlineData("chgrp mail /usr/local/bin && chmod g+w /usr/local/bin", "can be changed by users other than root")]
    [InlineData("chmod o+w /usr/local/bin", "can be changed by users other than root")]
    public async Task The_system_folder_must_belong_to_root_alone(string change, string reason)
    {
        foreach (var (image, prepare) in new[] { (Debian, AptInstall), (Alpine, "apk add -q curl openssl") })
        {
            var result = await RunAsync(
                image, $"{prepare} && {change} && {{ sh /script/install.sh --system; echo $?; ls -A /usr/local/bin; }}");

            Assert.Equal("1", result.StandardOutput.Trim().Split('\n')[^1]);
            Assert.Contains(reason, result.StandardError);
        }
    }

    [Fact]
    public async Task An_access_list_that_lets_another_user_write_to_the_system_folder_is_refused()
    {
        var result = await RunAsync(
            Debian,
            $"{AptInstall} && {{ apt-get install -y -qq --no-install-recommends acl >/dev/null 2>&1; }} && "
            + "setfacl -m u:nobody:rwx /usr/local/bin && { sh /script/install.sh --system; echo $?; ls -A /usr/local/bin; }");

        Assert.Equal("1", result.StandardOutput.Trim().Split('\n')[^1]);
        Assert.Contains("access control list", result.StandardError);
        Assert.Contains("setfacl -b /usr/local/bin", result.StandardError);
    }

    private Task<ProcessResult> RunAsync(string image, string commands) => ProcessRunner.RunAsync(
        "podman",
        [
            "run", "--rm", "--network", "host", "--env", $"TDKD_INSTALL_BASE_URL={_server.BaseUrl}",
            "--volume", $"{_directory.Root}:/script:ro", image, "sh", "-c", commands,
        ],
        new ProcessOptions { Timeout = TimeSpan.FromMinutes(8), KeepsLoginSession = true });
}
