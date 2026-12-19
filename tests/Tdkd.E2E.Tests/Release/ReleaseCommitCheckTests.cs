using System.Runtime.Versioning;
using Tdkd.TestSupport;

namespace Tdkd.E2E.Tests.Release;

/// <summary>
/// The check that the commit of a release tag is on main and that its CI is green, run against a stand-in for the `gh` program
/// that answers like the GitHub API.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class ReleaseCommitCheckTests : IDisposable
{
    private const string Commit = "0123456789abcdef0123456789abcdef01234567";

    private readonly TemporaryDirectory _directory = new();

    public ReleaseCommitCheckTests() => Assert.SkipWhen(OperatingSystem.IsWindows(), "The release workflow runs bash on Linux");

    public void Dispose() => _directory.Dispose();

    [Theory]
    [InlineData("identical")]
    [InlineData("behind")]
    public async Task A_commit_on_main_with_a_green_run_passes(string status)
    {
        var result = await RunAsync(status, "completed success");

        Assert.Equal(0, result.ExitCode);
    }

    [Theory]
    [InlineData("ahead")]
    [InlineData("diverged")]
    public async Task A_commit_that_main_does_not_contain_is_refused(string status)
    {
        var result = await RunAsync(status, "completed success");

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("is not on main", result.StandardOutput);
        Assert.Contains("Nothing was published", result.StandardOutput);
    }

    [Fact]
    public async Task Only_a_finished_successful_run_of_the_push_to_main_counts()
    {
        var result = await RunAsync("identical", "completed success");

        Assert.Equal(0, result.ExitCode);
        var asked = await File.ReadAllTextAsync(_directory.PathOf("asked"), TestContext.Current.CancellationToken);
        Assert.Contains($"api repos/vinhltt/sample/compare/main...{Commit}", asked);
        Assert.Contains("run list", asked);
        Assert.Contains("--workflow ci.yml", asked);
        Assert.Contains($"--commit {Commit}", asked);
        Assert.Contains("--branch main", asked);
        Assert.Contains("--event push", asked);
        Assert.Contains("--repo vinhltt/sample", asked);
    }

    [Theory]
    [InlineData("", "no run of ci.yml")]
    [InlineData("in_progress ", "still running")]
    [InlineData("queued ", "still running")]
    [InlineData("completed failure", "did not succeed")]
    [InlineData("completed cancelled", "did not succeed")]
    public async Task A_commit_without_a_green_run_is_refused_with_the_reason(string runs, string reason)
    {
        var result = await RunAsync("identical", runs);

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains(reason, result.StandardOutput);
        Assert.Contains("run the failed jobs of this release again", result.StandardOutput);
    }

    [Fact]
    public async Task One_green_run_is_enough_when_an_earlier_one_failed()
    {
        var result = await RunAsync("identical", "completed failure\ncompleted success");

        Assert.Equal(0, result.ExitCode);
    }

    [Fact]
    public async Task A_dry_run_only_warns()
    {
        var result = await RunAsync("ahead", "", warnOnly: true);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("::warning::", result.StandardOutput);
        Assert.DoesNotContain("::error::", result.StandardOutput);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_call_to_GitHub_that_fails_is_reported_and_stops_a_release(bool warnOnly)
    {
        var result = await RunAsync("fail", "", warnOnly);

        Assert.Equal(warnOnly ? 0 : 1, result.ExitCode);
        Assert.Contains("could not ask GitHub", result.StandardOutput);
    }

    private async Task<ProcessResult> RunAsync(string compareStatus, string runs, bool warnOnly = false)
    {
        var tools = Directory.CreateDirectory(_directory.PathOf("tools")).FullName;
        var stub = Path.Combine(tools, "gh");
        await File.WriteAllTextAsync(
            stub,
            "#!/bin/sh\n"
            + $"echo \"$*\" >>'{_directory.PathOf("asked")}'\n"
            + "case \"$1\" in\n"
            + "  api) [ \"$STUB_COMPARE\" != fail ] || { echo 'HTTP 403' >&2; exit 1; }; printf '%s\\n' \"$STUB_COMPARE\" ;;\n"
            + "  run) printf '%s\\n' \"$STUB_RUNS\" ;;\n"
            + "esac\n",
            TestContext.Current.CancellationToken);
        File.SetUnixFileMode(stub, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        return await ProcessRunner.RunAsync(
            "bash",
            [RepositoryRoot.PathOf("eng", "ci", "check-release-commit.sh")],
            new ProcessOptions
            {
                Environment = new Dictionary<string, string?>
                {
                    ["PATH"] = $"{tools}:{Environment.GetEnvironmentVariable("PATH")}",
                    ["GITHUB_SHA"] = Commit,
                    ["GITHUB_REPOSITORY"] = "vinhltt/sample",
                    ["STUB_COMPARE"] = compareStatus,
                    ["STUB_RUNS"] = runs,
                    ["WARN_ONLY"] = warnOnly ? "true" : "false",
                },
            });
    }
}
