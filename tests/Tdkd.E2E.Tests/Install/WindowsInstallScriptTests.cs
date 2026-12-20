using System.Diagnostics;
using System.Runtime.Versioning;
using Tdkd.TestSupport;

namespace Tdkd.E2E.Tests.Install;

/// <summary>What only the PowerShell script for Windows does.</summary>
[Collection(InstallsPrograms.Name)]
[SupportedOSPlatform("windows")]
public sealed class WindowsInstallScriptTests : IAsyncLifetime
{
    private readonly InstallUser _user;
    private readonly ThrowawayKey _key = new();
    private LocalReleases _server = null!;

    public WindowsInstallScriptTests()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Linux and macOS have a script of their own");
        _user = new InstallUser();
    }

    public async ValueTask InitializeAsync()
    {
        _server = await LocalReleases.StartAsync();
        var release = await SignedRelease.CreateAsync(_key);
        _server.Offered[release.Version] = release;
        _server.Latest = release.Version;
    }

    public async ValueTask DisposeAsync()
    {
        _user?.Dispose();
        _key.Dispose();
        if (_server is not null)
        {
            await _server.DisposeAsync();
        }
    }

    [Theory]
    [InlineData("pwsh")]
    [InlineData("powershell")]
    public async Task The_folder_is_added_once_to_the_path_and_other_entries_stay_as_they_are(string shell)
    {
        _user.Path.Set(@"%SAMPLE_FOLDER%\bin;C:\sample;");

        await InstallAsync(shell);
        await InstallAsync(shell);

        Assert.Equal([@"%SAMPLE_FOLDER%\bin", @"C:\sample", _user.InstallFolder], _user.Path.Entries);
    }

    [Theory]
    [InlineData("pwsh")]
    [InlineData("powershell")]
    public async Task A_running_program_is_replaced_and_its_old_file_goes_with_the_next_installation(string shell)
    {
        Directory.CreateDirectory(_user.InstallFolder);
        File.Copy(Path.Combine(Environment.SystemDirectory, "PING.EXE"), _user.Broker);
        using var running = Process.Start(
            new ProcessStartInfo(_user.Broker, ["-n", "120", "127.0.0.1"]) { RedirectStandardOutput = true })!;
        try
        {
            await InstallAsync(shell);

            Assert.False(running.HasExited, "The old program does not run, so this proves nothing");
            Assert.Equal([_user.Client, _user.Broker], _user.InstalledFiles.Take(2));
            Assert.StartsWith(_user.Broker + ".old", Assert.Single(_user.InstalledFiles.Skip(2)));
        }
        finally
        {
            running.Kill();
            await running.WaitForExitAsync(TestContext.Current.CancellationToken);
        }

        await InstallAsync(shell);
        Assert.Equal([_user.Client, _user.Broker], _user.InstalledFiles);
    }

    [Theory]
    [InlineData("pwsh")]
    [InlineData("powershell")]
    public async Task When_the_second_program_cannot_be_replaced_the_first_one_is_restored(string shell)
    {
        Directory.CreateDirectory(_user.InstallFolder);
        await File.WriteAllTextAsync(_user.Client, "old client", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(_user.Broker, "old broker", TestContext.Current.CancellationToken);

        ProcessResult result;
        await using (new FileStream(_user.Broker, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            result = await RunAsync(shell);
        }

        Assert.NotEqual(0, result.ExitCode);
        InstallScript.AssertSays("could not be replaced", result.StandardError);
        Assert.Equal([_user.Client, _user.Broker], _user.InstalledFiles);
        Assert.Equal("old client", await File.ReadAllTextAsync(_user.Client, TestContext.Current.CancellationToken));
        Assert.Equal("old broker", await File.ReadAllTextAsync(_user.Broker, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("pwsh")]
    [InlineData("powershell")]
    public async Task An_older_release_than_the_installed_programs_is_refused_unless_it_is_asked_for(string shell)
    {
        await InstallAsync(shell);
        var installed = await SignedRelease.ReadVersionAsync(_user.Client);
        _server.Latest = "0.0.0-a";

        var refused = await RunAsync(shell);

        Assert.NotEqual(0, refused.ExitCode);
        InstallScript.AssertSays($"version {installed} is installed, and the newest release is 0.0.0-a", refused.StandardError);
        InstallScript.AssertSays("-Version 0.0.0-a", refused.StandardError);
        Assert.Equal(installed, await SignedRelease.ReadVersionAsync(_user.Client));

        var asked = await InstallScript.Trusting(_key.PublicPem).RunAsync(_user, _server.BaseUrl, shell, ["-Version", "0.0.0-a"]);

        // Nothing is offered under that number, so it stops at the download, after it said that it goes back.
        Assert.NotEqual(0, asked.ExitCode);
        Assert.Contains($"Going back from {installed} to 0.0.0-a.", asked.StandardOutput);
    }

    [Theory]
    [InlineData("pwsh")]
    [InlineData("powershell")]
    public async Task A_folder_that_other_users_can_change_is_judged_before_a_program_in_it_is_started(string shell)
    {
        Directory.CreateDirectory(_user.InstallFolder);
        File.Copy(Path.Combine(Environment.SystemDirectory, "PING.EXE"), _user.Broker);
        var changed = await ProcessRunner.RunAsync("icacls", [_user.InstallFolder, "/grant", "*S-1-5-32-545:(OI)(CI)(M)"]);
        Assert.True(changed.ExitCode == 0, changed.StandardOutput + changed.StandardError);

        var result = await RunAsync(shell);

        Assert.NotEqual(0, result.ExitCode);
        Assert.DoesNotContain("Installing tdkd", result.StandardOutput);
        InstallScript.AssertSays("can be changed by users other than you and the administrators", result.StandardError);
    }

    [Theory]
    [InlineData("pwsh")]
    [InlineData("powershell")]
    public async Task A_folder_that_other_users_can_change_is_refused(string shell)
    {
        Directory.CreateDirectory(_user.InstallFolder);
        var changed = await ProcessRunner.RunAsync("icacls", [_user.InstallFolder, "/grant", "*S-1-5-32-545:(OI)(CI)(M)"]);
        Assert.True(changed.ExitCode == 0, changed.StandardOutput + changed.StandardError);

        var result = await RunAsync(shell);

        Assert.NotEqual(0, result.ExitCode);
        InstallScript.AssertSays($"{_user.InstallFolder} can be changed by users other than you and the administrators", result.StandardError);
        Assert.Empty(_user.InstalledFiles);
    }

    [Theory]
    [InlineData("pwsh")]
    [InlineData("powershell")]
    public async Task A_program_that_still_runs_from_an_earlier_installation_does_not_stop_the_next_one(string shell)
    {
        await InstallAsync(shell);
        File.Copy(Path.Combine(Environment.SystemDirectory, "PING.EXE"), _user.Broker, overwrite: true);
        using var running = Process.Start(
            new ProcessStartInfo(_user.Broker, ["-n", "120", "127.0.0.1"]) { RedirectStandardOutput = true })!;
        try
        {
            // The second run moves the running program aside to .old, and the third finds that file still in use.
            await InstallAsync(shell);
            await InstallAsync(shell);

            Assert.False(running.HasExited, "The old program does not run, so this proves nothing");
            Assert.Equal(_server.Offered.Keys.Single(), await SignedRelease.ReadVersionAsync(_user.Broker));
        }
        finally
        {
            running.Kill();
            await running.WaitForExitAsync(TestContext.Current.CancellationToken);
        }
    }

    private async Task InstallAsync(string shell)
    {
        var result = await RunAsync(shell);
        Assert.True(result.ExitCode == 0, $"Exit code {result.ExitCode}\n{result.StandardOutput}\n{result.StandardError}");
    }

    private Task<ProcessResult> RunAsync(string shell) =>
        InstallScript.Trusting(_key.PublicPem).RunAsync(_user, _server.BaseUrl, shell, []);
}
