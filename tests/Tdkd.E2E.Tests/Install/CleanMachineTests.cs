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

    [Theory]
    [InlineData(Debian, AptInstall)]
    [InlineData(Alpine, "apk add -q curl openssl")]
    public async Task A_system_install_does_not_start_the_programs_that_the_PATH_of_the_caller_names_first(string image, string prepare)
    {
        var result = await RunAsync(
            image,
            $"{prepare} && mkdir /evil && for tool in id uname grep sed find awk openssl curl mktemp ls dirname readlink cp mv chmod; do "
            + "printf '#!/bin/sh\\ntouch /evil/ran\\nexit 99\\n' >/evil/$tool; chmod 755 /evil/$tool; done && "
            + "{ PATH=/evil:$PATH sh /script/install.sh --system; echo status=$?; ls /evil; ls /usr/local/bin; }");

        Assert.Contains("status=0", result.StandardOutput);
        Assert.DoesNotContain("ran", result.StandardOutput.Split('\n').Where(line => line == "ran"));
        Assert.Contains("tdkd-broker", result.StandardOutput.Split('\n'));
    }

    [Fact]
    public async Task The_curlrc_of_the_user_is_not_read_by_a_system_install()
    {
        var result = await RunAsync(
            Debian,
            $"{AptInstall} && printf 'trace-ascii = /tmp/curlrc-was-read\\n' >\"$HOME/.curlrc\" && "
            + "{ sh /script/install.sh --system; echo status=$?; ls /tmp; }");

        Assert.Contains("status=0", result.StandardOutput);
        Assert.DoesNotContain("curlrc-was-read", result.StandardOutput);
    }

    [Fact]
    public async Task A_system_install_says_how_to_restart_a_service_that_runs_the_old_version()
    {
        var result = await RunAsync(Debian, $"{AptInstall} && sh /script/install.sh --system");

        Assert.Contains("sudo systemctl restart tdkd-broker", result.StandardOutput);
        Assert.DoesNotContain("tdkd-broker setup", result.StandardOutput);
    }

    [Fact]
    public async Task Where_ls_shows_no_access_list_a_folder_that_its_group_may_write_is_refused()
    {
        var result = await RunAsync(
            Alpine,
            "apk add -q curl openssl && adduser -D sample && cp /script/install.sh /tmp/install.sh && chmod 644 /tmp/install.sh && su -l sample -c \"mkdir -p ~/.local/bin && chmod 775 ~/.local/bin && "
            + $"TDKD_INSTALL_BASE_URL={_server.BaseUrl} sh /tmp/install.sh; echo status=\\$?; ls -A ~/.local/bin\"");

        Assert.Contains("status=1", result.StandardOutput);
        Assert.Contains("chmod g-w", result.StandardError);
        Assert.DoesNotContain("tdkd-broker", result.StandardOutput);
    }

    [Fact]
    public async Task A_group_that_is_not_the_private_group_of_the_user_is_not_taken_for_one()
    {
        var result = await RunAsync(
            Debian,
            $"{AptInstall} && cp /script/install.sh /tmp/install.sh && chmod 644 /tmp/install.sh && mkdir -p /tmp/sample-home/.local/bin && chown -R 4242:100 /tmp/sample-home && "
            + "chmod 775 /tmp/sample-home/.local/bin && { setpriv --reuid 4242 --regid 100 --clear-groups "
            + $"env HOME=/tmp/sample-home TDKD_INSTALL_BASE_URL={_server.BaseUrl} sh /tmp/install.sh; echo status=$?; "
            + "ls -A /tmp/sample-home/.local/bin; }");

        Assert.True(result.StandardOutput.Contains("status=1"), result.StandardOutput + result.StandardError);
        Assert.Contains("chmod go-w /tmp/sample-home/.local/bin", result.StandardError);
        Assert.DoesNotContain("tdkd-broker", result.StandardOutput);
    }

    [Fact]
    public async Task A_system_install_replaces_a_program_that_belongs_to_another_user_without_starting_it()
    {
        var result = await RunAsync(
            Debian,
            $"{AptInstall} && mkdir -p /usr/local/bin && printf '#!/bin/sh\\ntouch /tmp/started\\n' >/usr/local/bin/tdkd-broker && "
            + "chmod 755 /usr/local/bin/tdkd-broker && chown nobody /usr/local/bin/tdkd-broker && "
            + "{ sh /script/install.sh --system; echo status=$?; ls -ln /usr/local/bin; ls /tmp; }");

        Assert.Contains("status=0", result.StandardOutput);
        Assert.DoesNotContain("started", result.StandardOutput.Split('\n'));
        Assert.Matches(@"-rwxr-xr-x\s+1\s+0\s+\d+\s+\d+\s+\S+\s+\S+\s+\S+\s+tdkd-broker", result.StandardOutput);
        Assert.Contains("tdkd-broker is not started and is replaced", result.StandardError);
    }

    [Fact]
    public async Task A_user_install_replaces_programs_that_belong_to_another_user_without_starting_them()
    {
        var result = await RunAsync(
            Debian,
            $"{AptInstall} && cp /script/install.sh /tmp/install.sh && chmod 644 /tmp/install.sh && mkdir -p /tmp/sample-home/.local/bin && "
            + "for p in tdkd tdkd-broker; do printf '#!/bin/sh\\ntouch /tmp/started\\n' >/tmp/sample-home/.local/bin/$p; "
            + "chmod 755 /tmp/sample-home/.local/bin/$p; chown 4243 /tmp/sample-home/.local/bin/$p; done && "
            + "chown 4242:4242 /tmp/sample-home /tmp/sample-home/.local /tmp/sample-home/.local/bin && chmod 755 /tmp/sample-home /tmp/sample-home/.local && "
            + "{ setpriv --reuid 4242 --regid 4242 --clear-groups env HOME=/tmp/sample-home "
            + $"TDKD_INSTALL_BASE_URL={_server.BaseUrl} sh /tmp/install.sh; echo status=$?; ls -ln /tmp/sample-home/.local/bin; ls /tmp; }}");

        Assert.True(result.StandardOutput.Contains("status=0"), result.StandardOutput + result.StandardError);
        Assert.DoesNotContain("started", result.StandardOutput.Split('\n'));
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(result.StandardOutput, @"-rwxr-xr-x\s+1\s+4242\s+4242").Count);
    }

    [Fact]
    public async Task A_link_in_a_sticky_folder_that_belongs_to_another_user_is_refused()
    {
        var result = await RunAsync(
            Debian,
            $"{AptInstall} && mkdir -p /srv/real/.local/bin && setpriv --reuid nobody --regid nogroup --clear-groups ln -s /srv/real /tmp/linked-home && "
            + "{ HOME=/tmp/linked-home sh /script/install.sh; echo status=$?; ls -A /srv/real/.local/bin; }");

        Assert.Contains("status=1", result.StandardOutput);
        Assert.Contains("/tmp/linked-home is a link that does not belong to you or root", result.StandardError);
        Assert.DoesNotContain("tdkd-broker", result.StandardOutput);
    }

    [Fact]
    public async Task Without_getfacl_an_access_list_on_the_system_folder_stops_the_installation()
    {
        var result = await RunAsync(
            Debian,
            $"{AptInstall} && {{ apt-get install -y -qq --no-install-recommends acl >/dev/null 2>&1; }} && "
            + "setfacl -m u:nobody:rwx /usr/local/bin && mv /usr/bin/getfacl /usr/bin/getfacl.off && "
            + "{ sh /script/install.sh --system; echo status=$?; ls -A /usr/local/bin; }");

        Assert.Contains("status=1", result.StandardOutput);
        Assert.Contains("getfacl", result.StandardError);
        Assert.DoesNotContain("tdkd-broker", result.StandardOutput);
    }

    [Fact]
    public async Task A_system_folder_that_only_its_mode_opens_to_a_group_gets_the_advice_about_the_mode()
    {
        var result = await RunAsync(
            Debian,
            $"{AptInstall} && {{ apt-get install -y -qq --no-install-recommends acl >/dev/null 2>&1; }} && "
            + "chgrp staff /usr/local/bin && chmod 2775 /usr/local/bin && { sh /script/install.sh --system; echo status=$?; }");

        Assert.Contains("status=1", result.StandardOutput);
        Assert.Contains("Run: chmod go-w /usr/local/bin", result.StandardError);
        Assert.DoesNotContain("setfacl -b", result.StandardError);
    }

    private Task<ProcessResult> RunAsync(string image, string commands) => ProcessRunner.RunAsync(
        "podman",
        [
            "run", "--rm", "--network", "host", "--env", $"TDKD_INSTALL_BASE_URL={_server.BaseUrl}",
            "--volume", $"{_directory.Root}:/script:ro", image, "sh", "-c", commands,
        ],
        new ProcessOptions { Timeout = TimeSpan.FromMinutes(8), KeepsLoginSession = true });
}
