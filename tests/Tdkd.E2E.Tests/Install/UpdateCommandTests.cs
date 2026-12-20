using System.Runtime.Versioning;
using Tdkd.Contracts;
using Tdkd.TestSupport;
using Tdkd.TestSupport.Pty;

namespace Tdkd.E2E.Tests.Install;

/// <summary>
/// Runs <c>update</c> of the published broker on copies in a temporary folder. It only knows GitHub, so a successful update
/// is tested with the parts of the program, and with the real release after it is published.
/// </summary>
[Collection(InstallsPrograms.Name)]
public sealed class UpdateCommandTests : IDisposable
{
    private readonly InstallUser _user = new();

    public UpdateCommandTests()
    {
        Directory.CreateDirectory(_user.InstallFolder);
        File.Copy(PublishedBinaries.Client, _user.Client);
        File.Copy(PublishedBinaries.Broker, _user.Broker);
        if (!OperatingSystem.IsWindows())
        {
            foreach (var path in new[] { _user.InstallFolder, _user.Client, _user.Broker })
            {
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }
    }

    private Dictionary<string, string?> Environment => new()
    {
        [OperatingSystem.IsWindows() ? "LOCALAPPDATA" : "HOME"] = _user.Home,
    };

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
        await LetOthersWriteAsync(_user.Client);

        var result = await RunInTerminalAsync("--version", "999.0.0");

        Assert.Equal(ExitCodes.UnsafeEnvironment, result.ExitCode);
        Assert.Contains(OperatingSystem.IsWindows() ? "write access of other users" : "chmod go-w", result.Screen);
        AssertUnchanged();
    }

    [Fact]
    public async Task A_folder_with_an_access_list_for_another_user_is_refused()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux() && InstallScript.FindProgram("setfacl") is not null, "This machine has no setfacl");
        var acl = await ProcessRunner.RunAsync(InstallScript.FindProgram("setfacl")!, ["-m", "u:54321:rwx", _user.InstallFolder]);
        Assert.SkipUnless(acl.ExitCode == 0, "This file system keeps no ACL");

        var result = await RunInTerminalAsync("--version", "999.0.0");

        Assert.Equal(ExitCodes.UnsafeEnvironment, result.ExitCode);
        Assert.Contains("setfacl -b", result.Screen);
        AssertUnchanged();
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public async Task A_folder_above_that_others_can_change_is_refused()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows checks the folders above in its own way");
        var above = Path.GetDirectoryName(_user.InstallFolder)!;
        File.SetUnixFileMode(above, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
            | UnixFileMode.OtherWrite | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);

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

    private static async Task LetOthersWriteAsync(string file)
    {
        if (OperatingSystem.IsWindows())
        {
            var changed = await ProcessRunner.RunAsync("icacls", [file, "/grant", "*S-1-5-32-545:(M)"]);
            Assert.True(changed.ExitCode == 0, changed.StandardOutput + changed.StandardError);
            return;
        }

        File.SetUnixFileMode(file, File.GetUnixFileMode(file) | UnixFileMode.OtherWrite);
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
