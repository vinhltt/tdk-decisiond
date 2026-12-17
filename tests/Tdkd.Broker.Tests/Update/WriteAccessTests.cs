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
