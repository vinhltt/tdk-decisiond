using System.Runtime.Versioning;
using Tdkd.Broker.Commands;
using Tdkd.Broker.Platform;
using Tdkd.Broker.Platform.MacOS;
using Tdkd.Broker.Update;
using Tdkd.Contracts;
using Tdkd.Contracts.Configuration;
using Tdkd.TestSupport;

namespace Tdkd.Broker.Tests.Platform;

/// <summary>
/// The folders belong to the user of the tests, who stands in for root or for the account of the service. With real accounts,
/// the tests that install the service do the same.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class ServiceFoldersTests : IDisposable
{
    private const uint Stranger = 54321;
    private const UnixFileMode Private = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private const UnixFileMode PrivateFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    private readonly TemporaryDirectory _directory;
    private readonly ServicePaths _paths;

    /// <summary>As on macOS, where the other folders are below that of the settings.</summary>
    public ServiceFoldersTests()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows has folders and rules of its own");
        _directory = new TemporaryDirectory();
        var settings = _directory.PathOf("system", "tdkd");
        _paths = new ServicePaths(settings, Path.Combine(settings, "data"), Path.Combine(settings, "run"));
        foreach (var folder in (string[])[Above, _paths.SettingsDirectory, _paths.DataDirectory, _paths.RuntimeDirectory])
        {
            Directory.CreateDirectory(folder);
            File.SetUnixFileMode(folder, Private);
        }
    }

    public void Dispose() => _directory?.Dispose();

    private static uint Me => UnixFile.CurrentUser;

    private string Above => Path.GetDirectoryName(_paths.SettingsDirectory)!;

    private string Identity => Path.Combine(_paths.DataDirectory, "identity.key");

    /// <summary>The user of the tests is both the administrator and the service.</summary>
    private ServiceFolders Folders => new(_paths, administrator: Me);

    [Fact]
    public void Folders_of_the_service_are_accepted_and_so_are_folders_that_do_not_exist_yet()
    {
        WriteFile(Identity);
        Folders.RequireUsable(Me);
        Assert.Null(Folders.FindExposure(Me));
        Assert.Empty(Folders.FindFilesToTakeOver(Me));

        Directory.Delete(_paths.SettingsDirectory, recursive: true);
        Folders.RequireTrusted(service: null);
        Assert.Null(Folders.FindExposure(null));
    }

    [Theory]
    [InlineData("settings")]
    [InlineData("data")]
    [InlineData("run")]
    public void A_folder_of_the_service_that_is_a_link_is_refused_wherever_it_leads(string name)
    {
        var folder = name switch
        {
            "settings" => _paths.SettingsDirectory,
            "data" => _paths.DataDirectory,
            _ => _paths.RuntimeDirectory,
        };
        var elsewhere = _directory.PathOf("elsewhere");
        Directory.Move(folder, elsewhere);
        Directory.CreateSymbolicLink(folder, elsewhere);

        AssertRefused($"{folder} is a link", () => Folders.RequireTrusted(Me));
        AssertRefused($"{folder} is a link", () => Folders.RequireUsable(Me));
        AssertRefused($"{folder} is a link", () => Folders.RequirePlaces());

        // A link that leads nowhere is refused as well, because a command would create what it names.
        Directory.Delete(elsewhere, recursive: true);
        AssertRefused($"{folder} is a link", () => Folders.RequireTrusted(Me));
    }

    [Fact]
    public void A_file_in_the_place_of_a_folder_is_refused()
    {
        Directory.Delete(_paths.DataDirectory);
        WriteFile(_paths.DataDirectory);

        AssertRefused($"{_paths.DataDirectory} is not a folder", () => Folders.RequireTrusted(Me));
    }

    /// <summary>Who can change the folder above can put a link in the place of one of these later.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_place_that_others_can_change_is_refused_also_before_the_folders_exist(bool exist)
    {
        if (!exist)
        {
            Directory.Delete(_paths.SettingsDirectory, recursive: true);
        }

        File.SetUnixFileMode(Above, Private | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute);
        AssertRefused($"can change {Above}", () => Folders.RequireTrusted(Me));

        // Everybody may create a folder in such a place, and whoever comes first owns it.
        File.SetUnixFileMode(Above, Private | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute | UnixFileMode.StickyBit);
        AssertRefused($"can change {Above}", () => Folders.RequireTrusted(Me));
    }

    [Fact]
    public void A_folder_that_others_can_change_is_refused()
    {
        foreach (var folder in (string[])[_paths.SettingsDirectory, _paths.DataDirectory, _paths.RuntimeDirectory])
        {
            File.SetUnixFileMode(folder, Private | UnixFileMode.OtherWrite);
            AssertRefused($"can change {folder}", () => Folders.RequireTrusted(Me));
            File.SetUnixFileMode(folder, Private);
        }
    }

    /// <summary>
    /// Whoever made the folder also made what is in it. Giving all of that to root would hide it, and the service would use it.
    /// </summary>
    [Fact]
    public void The_folder_of_another_account_is_to_be_moved_away_and_not_taken_over()
    {
        Assert.SkipWhen(Environment.IsPrivilegedProcess, "Files of root are trusted by everybody");
        var folders = new ServiceFolders(_paths, administrator: Stranger);

        AssertRefused($"{_paths.SettingsDirectory} belongs to another account", () => folders.RequirePlaces());
        AssertRefused("Find out who made it before you move it away", () => folders.RequireTrusted(Me));
        Assert.DoesNotContain("must belong to", Assert.Throws<CommandException>(() => folders.RequireTrusted(Me)).Message);
    }

    /// <summary>What others put there keeps its owner, so the next run finds it.</summary>
    [Fact]
    public void Closing_a_folder_that_others_could_change_does_not_hide_what_they_put_there()
    {
        foreach (var folder in (string[])[Above, _paths.SettingsDirectory, _paths.DataDirectory, _paths.RuntimeDirectory])
        {
            File.SetUnixFileMode(folder, Private | UnixFileMode.OtherWrite);
            var refusal = Assert.Throws<CommandException>(() => Folders.RequireTrusted(Me));
            File.SetUnixFileMode(folder, Private);

            Assert.Contains("chmod go-w", refusal.Message);
            Assert.Contains("Leave the owner and the rights of what is in it as they are", refusal.Message);
            Assert.DoesNotContain("and what is in it must belong", refusal.Message);
        }
    }

    /// <summary>The user of the tests has an account here that is neither the administrator nor the service.</summary>
    [Fact]
    public void What_belongs_to_another_account_is_refused()
    {
        Assert.SkipWhen(Environment.IsPrivilegedProcess, "Files of root are trusted by everybody");
        WriteFile(Identity);
        var folders = new ServiceFolders(_paths, administrator: Stranger);

        Assert.Contains("belongs to another account", folders.FindProblem(Identity, service: null));
        Assert.Contains("belongs to another account", folders.FindProblem(Identity, service: Stranger + 1));
        Assert.Null(folders.FindProblem(Identity, service: Me));
    }

    [Fact]
    public void A_link_in_the_data_folder_is_refused()
    {
        var elsewhere = _directory.PathOf("elsewhere");
        WriteFile(elsewhere);
        File.CreateSymbolicLink(Identity, elsewhere);

        AssertRefused($"{Identity} is a link", () => Folders.RequireTrusted(Me));
        AssertRefused($"{Identity} is a link", () => Folders.RequireUsable(Me));
    }

    /// <summary>The service may write to the folder, so it must not get a file that root also has somewhere else.</summary>
    [Fact]
    public async Task A_file_that_is_also_somewhere_else_is_not_given_to_the_service()
    {
        WriteFile(Identity);
        Assert.Null(Folders.FindProblem(Identity, Stranger));
        Assert.Equal([Identity], Folders.FindFilesToTakeOver(Stranger));

        Assert.Equal(0, (await ProcessRunner.RunAsync("ln", [Identity, _directory.PathOf("second")])).ExitCode);

        Assert.Contains("second name", Folders.FindProblem(Identity, Stranger));
        Assert.Null(Folders.FindProblem(Identity, Me));
    }

    /// <summary>A copy made with sudo belongs to root, and the service cannot open it.</summary>
    [Fact]
    public void A_file_of_the_administrator_needs_an_installation_first()
    {
        WriteFile(Identity);

        AssertRefused("service install", () => Folders.RequireUsable(Stranger));
    }

    [Fact]
    public void An_identity_that_others_can_read_is_reported_with_the_command_that_closes_it()
    {
        WriteFile(Identity);
        File.SetUnixFileMode(Identity, PrivateFile | UnixFileMode.OtherRead);

        // Nobody gets past the folder.
        Assert.Null(Folders.FindExposure(Me));

        File.SetUnixFileMode(_paths.DataDirectory, Private | UnixFileMode.OtherExecute);
        Assert.Equal(new IdentityExposure(Identity, $"sudo chmod go= '{Identity}'"), Folders.FindExposure(Me));
        AssertRefused($"can read {Identity}", () => Folders.RequireClosed(Me));
        AssertRefused("replace them at their providers", () => Folders.RequireUsable(Me));

        File.SetUnixFileMode(Identity, PrivateFile);
        Assert.Null(Folders.FindExposure(Me));
    }

    /// <summary>Such a folder may be open to a group, so whoever may not look cannot say that it is closed.</summary>
    [Theory]
    [InlineData("settings")]
    [InlineData("data")]
    public void Whoever_may_not_look_learns_that_and_keeps_the_rest_of_the_state(string name)
    {
        Assert.SkipWhen(Environment.IsPrivilegedProcess, "Root may look everywhere");
        WriteFile(Identity);
        var state = new ServiceState { IsInstalled = true, IsRunning = true };
        Assert.Equal(state, Folders.Examine(state, Me));
        var closed = name == "settings" ? _paths.SettingsDirectory : _paths.DataDirectory;
        File.SetUnixFileMode(closed, UnixFileMode.GroupRead | UnixFileMode.GroupExecute);
        try
        {
            var examined = Folders.Examine(state, Me);

            Assert.Contains(_paths.DataDirectory, examined.NotExamined);
            Assert.Equal(state, examined with { NotExamined = null });
        }
        finally
        {
            File.SetUnixFileMode(closed, Private);
        }
    }

    /// <summary>The mode says that only the owner can read it, and the list of macOS counts first.</summary>
    [Fact]
    [SupportedOSPlatform("macos")]
    public async Task A_list_that_passes_on_the_right_to_read_is_found_and_can_be_taken_away()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "Access lists in this form exist on macOS");
        Assert.Null(Folders.FindExposure(Me));
        await AllowEveryoneAsync(_paths.DataDirectory);
        WriteFile(Identity);

        // The new file got the entry of its folder.
        Assert.Contains("everyone", (await ProcessRunner.RunAsync("/bin/ls", ["-le", Identity])).StandardOutput);
        Assert.Equal(_paths.DataDirectory, Folders.FindExposure(Me)?.Path);
        AssertRefused($"can read {_paths.DataDirectory}", () => Folders.RequireUsable(Me));
        Assert.Equal([Identity], Folders.FindFilesToTakeOver(Me));

        MacAccessList.Remove(_paths.DataDirectory, Identity);
        Assert.Null(Folders.FindExposure(Me));
        Assert.Empty(Folders.FindFilesToTakeOver(Me));
        Folders.RequireUsable(Me);

        static async Task AllowEveryoneAsync(string folder)
        {
            var changed = await ProcessRunner.RunAsync(
                "/bin/chmod", ["+a", "everyone allow list,search,read,readattr,file_inherit,directory_inherit", folder]);
            Assert.True(changed.ExitCode == 0, changed.StandardError);
        }
    }

    private static void WriteFile(string path)
    {
        File.WriteAllText(path, "sample");
        File.SetUnixFileMode(path, PrivateFile);
    }

    private static void AssertRefused(string expected, Action check)
    {
        var refusal = Assert.Throws<CommandException>(check);
        Assert.Equal(ExitCodes.UnsafeEnvironment, refusal.ExitCode);
        Assert.Contains(expected, refusal.Message);
        Assert.Contains("Nothing was changed.", refusal.Message);
    }
}
