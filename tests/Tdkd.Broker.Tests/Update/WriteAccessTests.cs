using System.Globalization;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Tdkd.Broker.Commands;
using Tdkd.Broker.Update;
using Tdkd.Contracts;
using Tdkd.TestSupport;

namespace Tdkd.Broker.Tests.Update;

public sealed class WriteAccessTests : IDisposable
{
    private const UnixFileMode Private = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private const uint User = 1000;
    private const uint Group = 1000;

    private static readonly string[] Accounts =
        ["root:x:0:0::/root:/bin/sh", "sample:x:1000:1000::/home/sample:/bin/sh", "other:x:1001:1001::/home/other:/bin/sh"];

    private static readonly string[] Groups = ["root:x:0:", "sample:x:1000:", "shared:x:1001:sample,other"];

    private readonly TemporaryDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    [Theory]
    [InlineData(User, Group, UnixFileMode.None, false)]
    [InlineData(0u, 0u, UnixFileMode.None, false)]
    [InlineData(0u, 0u, UnixFileMode.GroupWrite, false)]
    [InlineData(User, Group, UnixFileMode.GroupWrite, false)]
    [InlineData(User, Group, UnixFileMode.OtherWrite, true)]
    [InlineData(User, 1001u, UnixFileMode.None, false)]
    [InlineData(User, 1001u, UnixFileMode.GroupWrite, true)]
    [InlineData(User, 4711u, UnixFileMode.GroupWrite, true)]
    [InlineData(1001u, Group, UnixFileMode.None, true)]
    [UnsupportedOSPlatform("windows")]
    public void Owner_mode_and_a_private_group_decide(uint owner, uint group, UnixFileMode extra, bool expected) =>
        Assert.Equal(expected, WriteAccess.OthersCanWrite(new UnixFile(owner, group, Private | extra), User, Accounts, Groups));

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void A_group_with_another_member_or_without_an_entry_is_not_private()
    {
        var file = new UnixFile(User, Group, Private | UnixFileMode.GroupWrite);

        Assert.True(WriteAccess.OthersCanWrite(file, User, Accounts, ["sample:x:1000:other"]));
        Assert.True(WriteAccess.OthersCanWrite(file, User, [.. Accounts, "guest:x:1002:1000::/:/bin/sh"], Groups));
        Assert.True(WriteAccess.OthersCanWrite(file, User, Accounts, []));
        Assert.True(WriteAccess.OthersCanWrite(file, User, [], Groups));
        Assert.True(WriteAccess.OthersCanWrite(file, User, ["damaged", "a:b"], ["damaged", "::"]));
        Assert.False(WriteAccess.OthersCanWrite(file, User, Accounts, ["sample:x:1000:sample"]));
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public async Task Owner_group_and_mode_are_those_the_system_tools_report()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix files only");
        var file = _directory.PathOf("sample");
        File.WriteAllText(file, "sample");
        File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.GroupWrite | UnixFileMode.OtherExecute);

        // "ls -n" prints mode, links, owner and group in the same way on every system.
        string[] fields = await ListAsync(file);
        var actual = UnixFile.Read(file);

        Assert.Equal("-r---w---x", fields[0][..10]);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.GroupWrite | UnixFileMode.OtherExecute, actual.Mode);
        Assert.Equal((Number(fields[2]), Number(fields[3])), (actual.Owner, actual.Group));
        Assert.Equal(Number((await ProcessRunner.RunAsync("id", ["-u"])).StandardOutput), UnixFile.CurrentUser);

        var system = UnixFile.Read("/etc");
        fields = await ListAsync("/etc/.");
        Assert.Equal((Number(fields[2]), Number(fields[3])), (system.Owner, system.Group));
        Assert.Equal(0u, system.Owner);
        Assert.Throws<IOException>(() => UnixFile.Read(_directory.PathOf("missing")));
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public async Task An_entry_is_examined_itself_also_when_it_is_a_link()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix files only");
        var file = _directory.PathOf("sample");
        File.WriteAllText(file, "sample");
        var link = _directory.PathOf("link");
        File.CreateSymbolicLink(link, "/etc");
        var owner = UnixFile.CurrentUser;

        Assert.Equal(new UnixEntry(owner, 1, IsLink: false, IsDirectory: false), UnixFile.FindEntry(file));
        Assert.Equal(new UnixEntry(owner, 1, IsLink: true, IsDirectory: false), UnixFile.FindEntry(link));
        Assert.Equal((0u, false, true), UnixFile.FindEntry("/etc/.") is { } system ? (system.Owner, system.IsLink, system.IsDirectory) : default);

        Assert.Equal(0, (await ProcessRunner.RunAsync("ln", [file, _directory.PathOf("second")])).ExitCode);
        Assert.Equal(2u, UnixFile.FindEntry(file)!.Names);
        Assert.Null(UnixFile.FindEntry(_directory.PathOf("missing")));
        Assert.Null(UnixFile.FindEntry(Path.Combine(file, "below-a-file")));
    }

    [Fact]
    public void A_folder_of_this_user_is_accepted_until_others_may_write_to_it()
    {
        var folder = Directory.CreateDirectory(_directory.PathOf("bin")).FullName;
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(folder, Private);
        }

        WriteAccess.RequireExclusive(folder);
        LetOthersWrite(folder);

        var refusal = Assert.Throws<CommandException>(() => WriteAccess.RequireExclusive(folder));
        Assert.Equal(ExitCodes.UnsafeEnvironment, refusal.ExitCode);
    }

    /// <summary>The owner may give every right to anyone, so a stranger as the owner is as bad as a stranger who may write.</summary>
    [Fact]
    [SupportedOSPlatform("windows")]
    public async Task A_folder_that_belongs_to_somebody_else_is_refused_on_Windows()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only");
        Assert.SkipUnless(Environment.IsPrivilegedProcess, "Only an administrator can give a folder to another account");
        var folder = Directory.CreateDirectory(_directory.PathOf("bin")).FullName;
        WriteAccess.RequireExclusive(folder);

        var users = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);
        var changed = await ProcessRunner.RunAsync("icacls", [folder, "/setowner", $"*{users}"]);
        Assert.True(changed.ExitCode == 0, changed.StandardOutput + changed.StandardError);

        Assert.Throws<CommandException>(() => WriteAccess.RequireExclusive(folder));
        Assert.Throws<CommandException>(() => WriteAccess.RequireAdministratorsOnly(folder));
    }

    [Fact]
    [SupportedOSPlatform("windows")]
    public void Only_administrators_can_change_a_program_of_the_system()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only");

        WriteAccess.RequireAdministratorsOnly(Environment.SystemDirectory);
        WriteAccess.RequireAdministratorsOnly(Path.Combine(Environment.SystemDirectory, "cmd.exe"));
        WriteAccess.RequireAdministratorsOnly(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
    }

    /// <summary>The user is an administrator on the build server, but programs run without those rights on other machines.</summary>
    [Fact]
    [SupportedOSPlatform("windows")]
    public void A_folder_of_the_user_is_not_only_for_administrators()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only");
        var folder = Directory.CreateDirectory(_directory.PathOf("bin")).FullName;
        WriteAccess.RequireExclusive(folder);

        var refusal = Assert.Throws<CommandException>(() => WriteAccess.RequireAdministratorsOnly(folder));

        Assert.Equal(ExitCodes.UnsafeEnvironment, refusal.ExitCode);
        Assert.Contains(folder, refusal.Message);
    }

    /// <summary>An update of the programs of the service is as strict as the installation of the service.</summary>
    [Fact]
    public void On_Windows_the_user_who_asks_is_not_trusted_with_the_folder_of_the_service()
    {
        var folder = Directory.CreateDirectory(_directory.PathOf("bin")).FullName;
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(folder, Private);
            WriteAccess.RequireExclusiveForService(folder);
            LetOthersWrite(folder);
            Assert.Throws<CommandException>(() => WriteAccess.RequireExclusiveForService(folder));
            return;
        }

        WriteAccess.RequireExclusiveChain(folder);

        var refusal = Assert.Throws<CommandException>(() => WriteAccess.RequireExclusiveForService(folder));
        Assert.Contains("no administrators", refusal.Message);
        WriteAccess.RequireExclusiveForService(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
    }

    /// <summary>Whoever may delete a folder can put another one in its place, however well its content is protected.</summary>
    [Fact]
    [SupportedOSPlatform("windows")]
    public void A_protected_folder_below_one_of_the_user_is_refused()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only");
        Assert.SkipUnless(Environment.IsPrivilegedProcess, "Only an administrator can create such a folder");
        var folder = _directory.PathOf("bin");
        var security = new DirectorySecurity();
        security.SetSecurityDescriptorSddlForm("O:BAG:BAD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;0x1200a9;;;BU)");
        FileSystemAclExtensions.CreateDirectory(security, folder);

        var refusal = Assert.Throws<CommandException>(() => WriteAccess.RequireAdministratorsOnly(folder));

        Assert.Contains($"can change {_directory.Root}", refusal.Message);
    }

    private static void LetOthersWrite(string folder)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(folder, Private | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute);
            return;
        }

        var information = new DirectoryInfo(folder);
        var security = information.GetAccessControl();
        security.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null), FileSystemRights.Modify, AccessControlType.Allow));
        information.SetAccessControl(security);
    }

    private static async Task<string[]> ListAsync(string path) =>
        (await ProcessRunner.RunAsync("ls", ["-nd", path])).StandardOutput.Split(' ', StringSplitOptions.RemoveEmptyEntries);

    private static uint Number(string text) => uint.Parse(text.Trim(), CultureInfo.InvariantCulture);
}
