using System.Runtime.Versioning;
using Tdkd.TestSupport;

namespace Tdkd.E2E.Tests.Install;

/// <summary>What only the shell script for Linux and macOS does.</summary>
[Collection(InstallsPrograms.Name)]
[UnsupportedOSPlatform("windows")]
public sealed class ShellInstallScriptTests : IDisposable
{
    private const string NoServer = "http://127.0.0.1:9";

    private readonly InstallUser _user = new();

    public ShellInstallScriptTests() => Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows has a script of its own");

    public void Dispose() => _user.Dispose();

    [Theory]
    [InlineData("openssl")]
    [InlineData("curl")]
    public async Task A_missing_tool_is_named_and_nothing_is_downloaded(string missing)
    {
        await using var server = await LocalReleases.StartAsync();

        var result = await InstallScript.Released.RunAsync(
            _user, server.BaseUrl, "sh", [], path: CreateToolsWithout(missing));

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains($"this script needs: {missing}.", result.StandardError);
        Assert.Empty(server.Requests);
        Assert.Empty(_user.InstalledFiles);
    }

    [Fact]
    public async Task When_the_second_program_cannot_be_replaced_the_first_one_is_restored()
    {
        using var key = new ThrowawayKey();
        await using var server = await LocalReleases.StartAsync();
        var release = await SignedRelease.CreateAsync(key);
        server.Offered[release.Version] = release;
        Directory.CreateDirectory(_user.InstallFolder);
        await File.WriteAllTextAsync(_user.Client, "old client", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(_user.Broker, "old broker", TestContext.Current.CancellationToken);
        var tools = Directory.CreateDirectory(_user.PathOf("tools")).FullName;
        var realMove = InstallScript.FindProgram("mv");
        WriteProgram(
            Path.Combine(tools, "mv"), $"case \"$2\" in */tdkd-broker) exit 1 ;; esac\nexec {realMove} \"$@\"\n");

        var result = await InstallScript.Trusting(key.PublicPem).RunAsync(
            _user, server.BaseUrl, "sh", ["--version", release.Version],
            path: $"{tools}:{Environment.GetEnvironmentVariable("PATH")}");

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("tdkd-broker could not be replaced. Nothing was installed.", result.StandardError);
        Assert.Equal([_user.Client, _user.Broker], _user.InstalledFiles);
        Assert.Equal("old client", await File.ReadAllTextAsync(_user.Client, TestContext.Current.CancellationToken));
        Assert.Equal("old broker", await File.ReadAllTextAsync(_user.Broker, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task The_system_folder_is_only_for_root()
    {
        Assert.SkipWhen(Environment.IsPrivilegedProcess, "This is root");

        var result = await InstallScript.Released.RunAsync(_user, NoServer, "sh", ["--system"]);

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("sudo sh -s -- --system", result.StandardError);
    }

    [Theory]
    [InlineData("--sample")]
    [InlineData("--version")]
    [InlineData("1.0.0")]
    public async Task Unknown_options_are_wrong_usage(string option)
    {
        var result = await InstallScript.Released.RunAsync(_user, NoServer, "sh", [option]);

        Assert.Equal(2, result.ExitCode);
        Assert.Contains("usage: install.sh", result.StandardError);
    }

    /// <summary>A folder with every tool the script uses but one, to be the whole PATH.</summary>
    private string CreateToolsWithout(string missing)
    {
        var tools = Directory.CreateDirectory(_user.PathOf("tools")).FullName;
        string[] all =
            ["sh", "curl", "openssl", "uname", "grep", "sed", "mktemp", "mkdir", "cp", "mv", "rm", "chmod", "find", "id"];
        foreach (var tool in all.Where(tool => tool != missing))
        {
            File.CreateSymbolicLink(Path.Combine(tools, tool), InstallScript.FindProgram(tool)!);
        }

        return tools;
    }

    private static void WriteProgram(string file, string commands)
    {
        File.WriteAllText(file, "#!/bin/sh\n" + commands);
        File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }
}
