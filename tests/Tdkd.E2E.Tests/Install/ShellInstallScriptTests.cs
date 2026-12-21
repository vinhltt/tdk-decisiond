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
        Assert.Contains("/usr/bin/sudo /bin/sh -s -- --system", result.StandardError);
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

    [Fact]
    public async Task A_folder_that_every_user_may_change_is_refused_with_the_way_out()
    {
        Directory.CreateDirectory(_user.InstallFolder);
        File.SetUnixFileMode(_user.InstallFolder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
            | UnixFileMode.OtherWrite | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);

        var result = await InstallFromAsync([]);

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains($"chmod go-w {await PhysicalAsync(_user.InstallFolder)}", result.StandardError);
        Assert.Contains("Nothing was installed", result.StandardError);
        Assert.Empty(_user.InstalledFiles);
    }

    [Fact]
    public async Task A_folder_above_that_every_user_may_change_is_named()
    {
        var above = Path.GetDirectoryName(_user.InstallFolder)!;
        Directory.CreateDirectory(_user.InstallFolder);
        File.SetUnixFileMode(above, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
            | UnixFileMode.OtherWrite | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);

        var result = await InstallFromAsync([]);

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains($"chmod go-w {await PhysicalAsync(above)}", result.StandardError);
        Assert.Empty(_user.InstalledFiles);
    }

    [Fact]
    public async Task A_folder_above_with_the_sticky_bit_is_accepted()
    {
        var above = Path.GetDirectoryName(_user.InstallFolder)!;
        Directory.CreateDirectory(_user.InstallFolder);
        File.SetUnixFileMode(above, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
            | UnixFileMode.OtherWrite | UnixFileMode.OtherRead | UnixFileMode.OtherExecute | UnixFileMode.StickyBit);

        var result = await InstallFromAsync([]);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal([_user.Client, _user.Broker], _user.InstalledFiles);
    }

    [Fact]
    public async Task A_link_to_a_folder_that_others_can_reach_is_judged_by_the_real_folders()
    {
        var open = Directory.CreateDirectory(_user.PathOf("open")).FullName;
        var real = Directory.CreateDirectory(Path.Combine(open, "bin")).FullName;
        File.SetUnixFileMode(open, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
            | UnixFileMode.OtherWrite | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        Directory.CreateDirectory(Path.GetDirectoryName(_user.InstallFolder)!);
        Directory.CreateSymbolicLink(_user.InstallFolder, real);

        var result = await InstallFromAsync([]);

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains($"chmod go-w {await PhysicalAsync(open)}", result.StandardError);
        Assert.Empty(Directory.EnumerateFileSystemEntries(real));
    }

    [Fact]
    public async Task An_acl_that_lets_another_user_write_is_refused_and_one_that_only_reads_is_accepted()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux() && InstallScript.FindProgram("setfacl") is not null
            && InstallScript.FindProgram("getfacl") is not null, "This machine has no setfacl and getfacl");
        Directory.CreateDirectory(_user.InstallFolder);
        File.SetUnixFileMode(_user.InstallFolder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        await SetAclAsync(_user.InstallFolder, "u:54321:r-x");

        var accepted = await InstallFromAsync([]);
        Assert.Equal(0, accepted.ExitCode);
        File.Delete(_user.Client);
        File.Delete(_user.Broker);

        await SetAclAsync(_user.InstallFolder, "u:54321:rwx");
        var refused = await InstallFromAsync([]);

        Assert.NotEqual(0, refused.ExitCode);
        Assert.Contains($"setfacl -b {await PhysicalAsync(_user.InstallFolder)}", refused.StandardError);
        Assert.Empty(_user.InstalledFiles);
    }

    [Fact]
    public async Task An_older_release_than_the_installed_programs_is_refused_unless_it_is_asked_for()
    {
        await WriteInstalledProgramsAsync("9.9.9");

        var refused = await InstallFromAsync([]);

        Assert.NotEqual(0, refused.ExitCode);
        Assert.Contains("9.9.9 is installed", refused.StandardError);
        Assert.Contains($"--version {_release.Version}", refused.StandardError);
        Assert.Contains("Nothing was installed", refused.StandardError);
        Assert.Contains("9.9.9", await File.ReadAllTextAsync(_user.Client, TestContext.Current.CancellationToken));

        var asked = await InstallFromAsync(["--version", _release.Version]);

        Assert.Equal(0, asked.ExitCode);
        Assert.Contains($"Going back from 9.9.9 to {_release.Version}", asked.StandardOutput);
        Assert.Equal(await SignedRelease.ReadVersionAsync(_user.Client), _release.Version);
    }

    [Fact]
    public async Task The_same_version_or_a_program_that_does_not_run_does_not_stop_a_new_installation()
    {
        _release ??= await SignedRelease.CreateAsync(new ThrowawayKey());
        await WriteInstalledProgramsAsync(_release.Version);
        Assert.Equal(0, (await InstallFromAsync([])).ExitCode);

        await File.WriteAllTextAsync(_user.Client, "an older program", TestContext.Current.CancellationToken);
        var result = await InstallFromAsync([]);

        Assert.Equal(0, result.ExitCode);
        Assert.DoesNotContain("Going back", result.StandardOutput);
    }

    [Fact]
    public async Task A_staging_folder_that_an_earlier_run_left_behind_is_removed()
    {
        Directory.CreateDirectory(_user.InstallFolder);
        var stale = Directory.CreateDirectory(Path.Combine(_user.InstallFolder, ".tdkd-install.stale1")).FullName;
        File.WriteAllText(Path.Combine(stale, "tdkd"), "left over");
        Directory.SetLastWriteTime(stale, DateTime.Now.AddHours(-2));
        var recent = Directory.CreateDirectory(Path.Combine(_user.InstallFolder, ".tdkd-install.recent")).FullName;

        var result = await InstallFromAsync([]);

        Assert.Equal(0, result.ExitCode);
        Assert.False(Directory.Exists(stale));
        Assert.True(Directory.Exists(recent));
    }

    [Fact]
    public async Task A_program_that_others_may_change_is_replaced_and_not_started()
    {
        var marker = _user.PathOf("started");
        Directory.CreateDirectory(_user.InstallFolder);
        File.SetUnixFileMode(_user.InstallFolder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        await WritePlantedProgramAsync(_user.Client, marker, UnixFileMode.OtherWrite);

        var result = await InstallFromAsync([]);

        Assert.Equal(0, result.ExitCode);
        Assert.False(File.Exists(marker), "The program of the folder was started");
        Assert.Contains("tdkd is not started and is replaced", result.StandardError);
        Assert.DoesNotContain("echo ran", await File.ReadAllTextAsync(_user.Client, TestContext.Current.CancellationToken));
    }

    /// <summary>It does not come back when the installation fails, and the message does not claim that nothing has changed.</summary>
    [Fact]
    public async Task A_client_that_others_may_change_is_removed_when_the_broker_cannot_be_replaced()
    {
        var marker = _user.PathOf("started");
        Directory.CreateDirectory(_user.InstallFolder);
        File.SetUnixFileMode(_user.InstallFolder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        await WritePlantedProgramAsync(_user.Client, marker, UnixFileMode.OtherWrite);
        await File.WriteAllTextAsync(_user.Broker, "old broker", TestContext.Current.CancellationToken);
        using var key = new ThrowawayKey();
        await using var server = await LocalReleases.StartAsync();
        var release = await SignedRelease.CreateAsync(key);
        server.Offered[release.Version] = release;
        var tools = Directory.CreateDirectory(_user.PathOf("tools")).FullName;
        WriteProgram(
            Path.Combine(tools, "mv"),
            $"case \"$2\" in */tdkd-broker) exit 1 ;; esac\nexec {InstallScript.FindProgram("mv")} \"$@\"\n");

        var result = await InstallScript.Trusting(key.PublicPem).RunAsync(
            _user, server.BaseUrl, "sh", ["--version", release.Version],
            path: $"{tools}:{Environment.GetEnvironmentVariable("PATH")}");

        Assert.NotEqual(0, result.ExitCode);
        Assert.False(File.Exists(marker), "The program of the folder was started");
        Assert.Contains("tdkd was removed, because another account could have changed it", result.StandardError);
        Assert.DoesNotContain("Nothing was installed", result.StandardError);
        Assert.Equal([_user.Broker], _user.InstalledFiles);
    }

    [Fact]
    public async Task A_program_in_a_folder_that_others_may_change_is_not_started()
    {
        var marker = _user.PathOf("started");
        Directory.CreateDirectory(_user.InstallFolder);
        await WritePlantedProgramAsync(_user.Client, marker, 0);
        File.SetUnixFileMode(_user.InstallFolder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
            | UnixFileMode.OtherWrite | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);

        var result = await InstallFromAsync([]);

        Assert.NotEqual(0, result.ExitCode);
        Assert.False(File.Exists(marker), "The program of the folder was started");
    }

    [Fact]
    public async Task A_link_in_a_folder_that_every_user_may_change_is_refused_and_the_folder_is_named()
    {
        var real = Directory.CreateDirectory(_user.PathOf("real", "bin")).FullName;
        var holder = Directory.CreateDirectory(Path.GetDirectoryName(_user.InstallFolder)!).FullName;
        Directory.CreateSymbolicLink(_user.InstallFolder, real);
        File.SetUnixFileMode(holder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
            | UnixFileMode.OtherWrite | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);

        var result = await InstallFromAsync([]);

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains($"chmod go-w {await PhysicalAsync(holder)}", result.StandardError);
        Assert.Empty(Directory.EnumerateFileSystemEntries(real));
    }

    [Fact]
    public async Task Without_getfacl_an_access_list_on_the_install_folder_stops_the_installation()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux() && InstallScript.FindProgram("setfacl") is not null, "This machine has no setfacl");
        Directory.CreateDirectory(_user.InstallFolder);
        File.SetUnixFileMode(_user.InstallFolder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        await SetAclAsync(_user.InstallFolder, "u:54321:rwx");

        var result = await InstallFromAsync([], path: CreateToolsWithout(""));

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("getfacl", result.StandardError);
        Assert.Empty(_user.InstalledFiles);
    }

    [Fact]
    public async Task Without_getfacl_an_access_list_on_an_installed_program_keeps_it_from_being_started_and_it_is_replaced()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux() && InstallScript.FindProgram("setfacl") is not null, "This machine has no setfacl");
        var marker = _user.PathOf("started");
        Directory.CreateDirectory(_user.InstallFolder);
        File.SetUnixFileMode(_user.InstallFolder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        await WritePlantedProgramAsync(_user.Client, marker, 0);
        await SetAclAsync(_user.Client, "u:54321:rwx");

        var result = await InstallFromAsync([], path: CreateToolsWithout(""));

        Assert.Equal(0, result.ExitCode);
        Assert.False(File.Exists(marker), "The program of the folder was started");
        Assert.Contains("is not started and is replaced", result.StandardError);
    }

    [Theory]
    [InlineData("find")]
    [InlineData("ls")]
    [InlineData("awk")]
    [InlineData("getfacl")]
    public async Task A_check_that_cannot_be_carried_out_refuses_and_installs_nothing(string broken)
    {
        Assert.SkipWhen(broken == "getfacl" && OperatingSystem.IsMacOS(), "The script reads access lists with ls -le on macOS");
        var tools = CreateToolsWithout(broken == "getfacl" ? "" : broken);
        WriteProgram(Path.Combine(tools, broken), "exit 1\n");

        var result = await InstallFromAsync([], path: tools);

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("Nothing was installed", result.StandardError);
        Assert.Empty(_user.InstalledFiles);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task On_macOS_an_access_list_of_a_sticky_folder_above_counts_as_well(bool listAllowsDelete)
    {
        // This machine is made to look like macOS: uname says Darwin, and the ls of the system names a list for the folder.
        var tools = CreateToolsWithout("uname");
        WriteProgram(Path.Combine(tools, "uname"), "case \"$1\" in -s) echo Darwin ;; *) echo x86_64 ;; esac\n");
        var list = Path.Combine(_user.PathOf("stub"), "ls");
        Directory.CreateDirectory(Path.GetDirectoryName(list)!);
        var entry = listAllowsDelete ? "echo ' 0: group:everyone allow add_file,delete_child'" : ":";
        WriteProgram(list, $"case \"$2\" in */.local) echo \"drwxrwxrwt+ 2 u g 64 d $2\"; {entry} ;; *) echo \"drwxr-xr-x 2 u g 64 d $2\" ;; esac\n");
        var above = Path.GetDirectoryName(_user.InstallFolder)!;
        Directory.CreateDirectory(_user.InstallFolder);

        // No group is private on macOS, so no folder on the way may be writable by a group.
        foreach (var folder in new[] { Path.GetDirectoryName(_user.Home)!, _user.Home, _user.InstallFolder })
        {
            File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }

        File.SetUnixFileMode(above, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
            | UnixFileMode.OtherWrite | UnixFileMode.OtherRead | UnixFileMode.OtherExecute | UnixFileMode.StickyBit);

        var result = await InstallScript.Released.Replacing("/bin/ls -led", $"{list} -led").RunAsync(_user, NoServer, "sh", [], path: tools);

        Assert.NotEqual(0, result.ExitCode);
        if (listAllowsDelete)
        {
            Assert.Contains($"{await PhysicalAsync(above)} has an access control list", result.StandardError);
            Assert.Contains("chmod -N", result.StandardError);
        }
        else
        {
            Assert.DoesNotContain("access control list", result.StandardError);
        }
    }

    [Theory]
    [InlineData("find", "exit 0")]
    [InlineData("find", "echo \"$1\"")]
    [InlineData("getfacl", "exit 0")]
    [InlineData("getfacl", "echo user::rwx")]
    public async Task A_tool_that_answers_nothing_or_too_much_has_not_answered(string tool, string commands)
    {
        Assert.SkipWhen(tool == "getfacl" && OperatingSystem.IsMacOS(), "The script reads access lists with ls -le on macOS");
        var tools = CreateToolsWithout(tool == "getfacl" ? "" : tool);
        WriteProgram(Path.Combine(tools, tool), commands + "\n");

        var result = await InstallFromAsync([], path: tools);

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("Nothing was installed", result.StandardError);
        Assert.Empty(_user.InstalledFiles);
    }

    [Fact]
    public async Task A_line_break_in_the_install_path_is_refused_with_its_own_message()
    {
        var home = $"{_user.Home}\nsample";

        var result = await InstallFromAsync([], new Dictionary<string, string?> { ["HOME"] = home });

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("line break", result.StandardError);
        Assert.False(Directory.Exists(home), "A folder was made under the name with the line break");
    }

    [Fact]
    public async Task A_folder_that_a_link_enters_and_leaves_again_counts_as_well()
    {
        var open = Directory.CreateDirectory(_user.PathOf("open")).FullName;
        Directory.CreateDirectory(Path.Combine(open, "inner"));
        var safe = Directory.CreateDirectory(_user.PathOf("safe")).FullName;
        File.SetUnixFileMode(open, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
            | UnixFileMode.OtherWrite | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        Directory.CreateDirectory(Path.GetDirectoryName(_user.InstallFolder)!);
        Directory.CreateSymbolicLink(_user.InstallFolder, Path.Combine(open, "inner", "..", "..", "safe"));

        var result = await InstallFromAsync([]);

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains($"chmod go-w {await PhysicalAsync(open)}", result.StandardError);
        Assert.Empty(Directory.EnumerateFileSystemEntries(safe));
    }

    [Fact]
    public async Task A_link_in_a_sticky_folder_that_the_user_owns_is_accepted()
    {
        var real = Directory.CreateDirectory(_user.PathOf("real", "bin")).FullName;
        var holder = Directory.CreateDirectory(Path.GetDirectoryName(_user.InstallFolder)!).FullName;
        Directory.CreateSymbolicLink(_user.InstallFolder, real);
        File.SetUnixFileMode(holder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
            | UnixFileMode.OtherWrite | UnixFileMode.OtherRead | UnixFileMode.OtherExecute | UnixFileMode.StickyBit);

        var result = await InstallFromAsync([]);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(2, Directory.EnumerateFileSystemEntries(real).Count());
    }

    [Fact]
    public async Task A_link_with_a_relative_target_and_a_link_to_a_link_are_followed()
    {
        var real = Directory.CreateDirectory(_user.PathOf("home", "elsewhere", "bin")).FullName;
        var holder = Directory.CreateDirectory(Path.GetDirectoryName(_user.InstallFolder)!).FullName;
        Directory.CreateSymbolicLink(Path.Combine(holder, "second"), "../elsewhere/bin");
        Directory.CreateSymbolicLink(_user.InstallFolder, "second");

        var result = await InstallFromAsync([]);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(2, Directory.EnumerateFileSystemEntries(real).Count());
    }

    [Fact]
    public async Task A_link_that_leads_to_itself_is_refused()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_user.InstallFolder)!);
        Directory.CreateSymbolicLink(_user.InstallFolder, _user.InstallFolder);

        var result = await InstallFromAsync([]);

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("too many links", result.StandardError);
    }

    [Fact]
    public async Task A_missing_or_unusable_TMPDIR_does_not_matter_because_nothing_is_kept_there()
    {
        var result = await InstallFromAsync([], new Dictionary<string, string?> { ["TMPDIR"] = _user.PathOf("missing") });

        Assert.Equal(0, result.ExitCode);
        Assert.Equal([_user.Client, _user.Broker], _user.InstalledFiles);
    }

    [Fact]
    public async Task A_system_install_asks_root_the_system_and_not_the_programs_the_PATH_names_first()
    {
        Assert.SkipWhen(Environment.IsPrivilegedProcess, "This is root");
        var marker = _user.PathOf("started");
        var tools = Directory.CreateDirectory(_user.PathOf("tools")).FullName;
        WriteProgram(Path.Combine(tools, "id"), $"echo ran >{marker}\necho 0\n");

        var result = await InstallScript.Released.RunAsync(
            _user, NoServer, "sh", ["--system"], path: $"{tools}:{Environment.GetEnvironmentVariable("PATH")}");

        Assert.NotEqual(0, result.ExitCode);
        Assert.False(File.Exists(marker), "A program of the PATH ran before the system folders were chosen");
        Assert.Contains("must run as root", result.StandardError);
    }

    private SignedRelease _release = null!;

    private static async Task WritePlantedProgramAsync(string file, string marker, UnixFileMode extra)
    {
        await File.WriteAllTextAsync(file, $"#!/bin/sh\necho ran >{marker}\necho 9.9.9\n", TestContext.Current.CancellationToken);
        File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | extra);
    }

    /// <summary>The place of a folder without links, which is what the script names: on macOS the temporary folder is behind one.</summary>
    private static async Task<string> PhysicalAsync(string folder) =>
        (await ProcessRunner.RunAsync("sh", ["-c", "cd \"$1\" && pwd -P", "sh", folder])).StandardOutput.Trim();

    private async Task<ProcessResult> InstallFromAsync(
        string[] options, IReadOnlyDictionary<string, string?>? variables = null, string? path = null)
    {
        using var key = new ThrowawayKey();
        await using var server = await LocalReleases.StartAsync();
        _release ??= await SignedRelease.CreateAsync(key);
        _release.Sign(key);
        server.Offered[_release.Version] = _release;
        server.Latest = _release.Version;
        return await InstallScript.Trusting(key.PublicPem).RunAsync(_user, server.BaseUrl, "sh", options, path, variables);
    }

    private async Task WriteInstalledProgramsAsync(string version)
    {
        Directory.CreateDirectory(_user.InstallFolder);
        foreach (var program in new[] { _user.Client, _user.Broker })
        {
            await File.WriteAllTextAsync(program, $"#!/bin/sh\necho {version}\n", TestContext.Current.CancellationToken);
            File.SetUnixFileMode(program, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    private static async Task SetAclAsync(string path, string entry)
    {
        var result = await ProcessRunner.RunAsync(InstallScript.FindProgram("setfacl")!, ["-m", entry, path]);
        Assert.SkipUnless(result.ExitCode == 0, "This file system keeps no ACL");
    }

    /// <summary>A folder with every tool the script uses but one, to be the whole PATH.</summary>
    private string CreateToolsWithout(string missing)
    {
        var tools = Directory.CreateDirectory(_user.PathOf("tools")).FullName;
        string[] all =
            ["sh", "curl", "openssl", "uname", "grep", "sed", "mktemp", "mkdir", "cp", "mv", "rm", "chmod", "find", "id", "awk", "ls", "dirname", "readlink"];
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
