using System.Runtime.Versioning;
using Tdkd.Contracts;
using Tdkd.TestSupport;
using Tdkd.TestSupport.Pty;

namespace Tdkd.E2E.Tests.Install;

/// <summary>
/// Runs <c>update</c> of the published broker on copies in a temporary folder. It only knows GitHub, so a successful update
/// is tested with the parts of the program, and with the real release after it is published.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class UpdateCommandTests : IDisposable
{
    private readonly InstallUser _user = new();

    public UpdateCommandTests()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The Windows broker has no terminal support yet, so it refuses every update");
        Directory.CreateDirectory(
            _user.InstallFolder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        File.Copy(PublishedBinaries.Client, _user.Client);
        File.Copy(PublishedBinaries.Broker, _user.Broker);
        foreach (var program in new[] { _user.Client, _user.Broker })
        {
            File.SetUnixFileMode(program, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    private Dictionary<string, string?> Environment => new() { ["HOME"] = _user.Home, ["XDG_RUNTIME_DIR"] = null };

    public void Dispose() => _user.Dispose();

    [Theory]
    [InlineData]
    [InlineData("--version", "1.0.0", "--force")]
    public async Task Without_a_terminal_it_is_refused(params string[] options)
    {
        var result = await NoControllingTerminal.RunAsync(
            _user.Broker, ["update", .. options], new ProcessOptions { Environment = Environment });

        Assert.Equal(ExitCodes.NoTerminal, result.ExitCode);
        Assert.Contains("needs your terminal", result.StandardError);
        AssertUnchanged();
    }

    [Fact]
    public async Task Programs_that_others_can_change_are_refused()
    {
        File.SetUnixFileMode(_user.Client, File.GetUnixFileMode(_user.Client) | UnixFileMode.OtherWrite);

        var result = await RunInTerminalAsync("--version", "999.0.0");

        Assert.Equal(ExitCodes.UnsafeEnvironment, result.ExitCode);
        Assert.Contains("chmod go-w", result.Screen);
        AssertUnchanged();
    }

    /// <summary>Goes through the certificate check of the static program to GitHub, which has no such release.</summary>
    [Fact]
    public async Task A_version_that_was_never_released_is_reported()
    {
        InstallSmoke.RequireNetwork();

        var result = await RunInTerminalAsync("--version", "999.0.0");

        Assert.Contains("There is no release 999.0.0", result.Screen);
        Assert.Equal(ExitCodes.InvalidUsage, result.ExitCode);
        AssertUnchanged();
    }

    private Task<PtyResult> RunInTerminalAsync(params string[] options) =>
        PtyHarness.RunAsync(new PtyCommand(_user.Broker, ["update", .. options]) { Environment = Environment });

    private void AssertUnchanged()
    {
        Assert.Equal([_user.Client, _user.Broker], _user.InstalledFiles);
        Assert.Equal(File.ReadAllBytes(PublishedBinaries.Client), File.ReadAllBytes(_user.Client));
        Assert.Equal(File.ReadAllBytes(PublishedBinaries.Broker), File.ReadAllBytes(_user.Broker));
    }
}
