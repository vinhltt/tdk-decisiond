using System.Buffers.Binary;
using System.Runtime.Versioning;
using Tdkd.Broker.Commands;
using Tdkd.Broker.Update;
using Tdkd.Contracts;
using Tdkd.TestSupport;

namespace Tdkd.Broker.Tests.Update;

/// <summary>Write access that an extended ACL gives, and the folders above a folder.</summary>
[UnsupportedOSPlatform("windows")]
public sealed class WriteAccessAclTests : IDisposable
{
    private const ushort UserOwner = 0x01;
    private const ushort User = 0x02;
    private const ushort GroupOwner = 0x04;
    private const ushort Group = 0x08;
    private const ushort Mask = 0x10;
    private const ushort Other = 0x20;
    private const ushort Read = 4;
    private const ushort ReadWrite = 6;
    private const ushort ReadExecute = 5;
    private const ushort All = 7;
    private const uint Me = 1000;
    private const uint Stranger = 54321;

    private const UnixFileMode Private = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    private static readonly string[] Accounts =
        ["root:x:0:0::/root:/bin/sh", "sample:x:1000:1000::/home/sample:/bin/sh", "other:x:1001:1001::/home/other:/bin/sh"];

    private static readonly string[] Groups = ["root:x:0:", "sample:x:1000:", "shared:x:1001:sample,other"];

    private readonly TemporaryDirectory _directory;

    public WriteAccessAclTests()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix modes and access lists do not exist on Windows");
        _directory = new TemporaryDirectory();
    }

    public void Dispose() => _directory?.Dispose();

    // A folder that root owns, with a group that root is in: the mode of /usr/local/bin.
    private static UnixFile SystemFolder(UnixFileMode mode = Private | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute) =>
        new(0, 0, mode);

    [Fact]
    public void A_named_user_who_may_write_is_another_writer_even_in_a_group_of_root()
    {
        var acl = Acl((UserOwner, All, 0), (User, All, Stranger), (GroupOwner, ReadExecute, 0), (Mask, All, 0), (Other, ReadExecute, 0));

        Assert.True(WriteAccess.OthersCanWrite(SystemFolder(), Me, Accounts, Groups, acl));
    }

    [Fact]
    public void A_named_user_who_may_write_is_refused_beside_a_private_group()
    {
        var folder = new UnixFile(Me, Me, Private | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute);
        var acl = Acl((UserOwner, All, 0), (User, All, Stranger), (GroupOwner, 0, 0), (Mask, All, 0), (Other, 0, 0));

        Assert.True(WriteAccess.OthersCanWrite(folder, Me, Accounts, Groups, acl));
    }

    [Fact]
    public void The_mask_takes_the_right_of_a_named_user_away()
    {
        var acl = Acl((UserOwner, All, 0), (User, All, Stranger), (GroupOwner, ReadExecute, 0), (Mask, ReadExecute, 0), (Other, ReadExecute, 0));

        Assert.False(WriteAccess.OthersCanWrite(SystemFolder(Private | UnixFileMode.GroupExecute), Me, Accounts, Groups, acl));
    }

    [Fact]
    public void A_named_user_who_may_only_read_is_accepted_beside_a_private_group_that_may_write()
    {
        // The mask is the group part of the mode, and it allows writing because of the group of the folder, not the named user.
        var folder = new UnixFile(Me, Me, Private | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute);
        var acl = Acl((UserOwner, All, 0), (User, ReadExecute, Stranger), (GroupOwner, All, 0), (Mask, All, 0), (Other, 0, 0));

        Assert.False(WriteAccess.OthersCanWrite(folder, Me, Accounts, Groups, acl));
    }

    [Fact]
    public void The_group_part_of_the_mode_is_the_mask_when_there_is_an_acl()
    {
        // The mask allows writing for the sake of a named user who is this user; the group of the folder only reads.
        var folder = new UnixFile(Me, 1001, Private | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute);
        var acl = Acl((UserOwner, All, 0), (User, All, Me), (GroupOwner, ReadExecute, 0), (Mask, All, 0), (Other, 0, 0));

        Assert.False(WriteAccess.OthersCanWrite(folder, Me, Accounts, Groups, acl));
    }

    [Fact]
    public void A_group_of_the_folder_that_may_write_is_refused_unless_it_is_private()
    {
        var acl = Acl((UserOwner, All, 0), (GroupOwner, ReadWrite, 0), (Mask, All, 0), (Other, 0, 0));

        Assert.True(WriteAccess.OthersCanWrite(new UnixFile(Me, 1001, Private | UnixFileMode.GroupWrite), Me, Accounts, Groups, acl));
        Assert.False(WriteAccess.OthersCanWrite(new UnixFile(Me, Me, Private | UnixFileMode.GroupWrite), Me, Accounts, Groups, acl));
    }

    [Fact]
    public void A_named_group_that_may_write_is_refused_unless_it_is_root_or_private()
    {
        var folder = SystemFolder();

        Assert.True(WriteAccess.OthersCanWrite(folder, Me, Accounts, Groups, Acl((Group, ReadWrite, 1001), (GroupOwner, Read, 0), (Mask, All, 0))));
        Assert.False(WriteAccess.OthersCanWrite(folder, Me, Accounts, Groups, Acl((Group, ReadWrite, Me), (GroupOwner, Read, 0), (Mask, All, 0))));
        Assert.False(WriteAccess.OthersCanWrite(folder, Me, Accounts, Groups, Acl((User, ReadWrite, Me), (User, ReadWrite, 0), (GroupOwner, Read, 0), (Mask, All, 0))));
    }

    [Fact]
    public void An_acl_that_cannot_be_read_counts_as_giving_access()
    {
        Assert.True(WriteAccess.OthersCanWrite(SystemFolder(), Me, Accounts, Groups, [2, 0, 0, 0, 1]));
        Assert.True(WriteAccess.OthersCanWrite(SystemFolder(), Me, Accounts, Groups, [9, 0, 0, 0]));
    }

    [Fact]
    public void A_folder_above_may_be_open_to_all_when_only_its_owner_can_remove_an_entry()
    {
        var sticky = new UnixFile(0, 0, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead
            | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute
            | UnixFileMode.StickyBit);
        var open = new UnixFile(0, 0, sticky.Mode & ~UnixFileMode.StickyBit);

        Assert.False(WriteAccess.OthersCanWrite(sticky, Me, Accounts, Groups, ancestor: true));
        Assert.True(WriteAccess.OthersCanWrite(sticky, Me, Accounts, Groups));
        Assert.True(WriteAccess.OthersCanWrite(open, Me, Accounts, Groups, ancestor: true));
        Assert.True(WriteAccess.OthersCanWrite(new UnixFile(Stranger, 0, sticky.Mode), Me, Accounts, Groups, ancestor: true));
    }

    [Fact]
    public async Task A_folder_with_an_acl_for_another_user_is_refused_and_one_that_only_reads_is_accepted()
    {
        var folder = Directory.CreateDirectory(_directory.PathOf("bin")).FullName;
        File.SetUnixFileMode(folder, Private);
        Assert.SkipUnless(await SetAclAsync(folder, $"u:{Stranger}:r-x"), "This machine cannot set an ACL here");

        WriteAccess.RequireExclusive(folder);

        Assert.True(await SetAclAsync(folder, $"u:{Stranger}:rwx"));
        var refusal = Assert.Throws<CommandException>(() => WriteAccess.RequireExclusive(folder));
        Assert.Equal(ExitCodes.UnsafeEnvironment, refusal.ExitCode);
        Assert.Contains("setfacl -b", refusal.Message);
    }

    [Fact]
    public void A_folder_above_that_others_can_change_is_refused_with_its_name()
    {
        var above = Directory.CreateDirectory(_directory.PathOf("above")).FullName;
        var folder = Directory.CreateDirectory(Path.Combine(above, "bin")).FullName;
        File.SetUnixFileMode(folder, Private);
        File.SetUnixFileMode(above, Private | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute);

        var refusal = Assert.Throws<CommandException>(() => WriteAccess.RequireExclusiveChain(folder));

        Assert.Equal(ExitCodes.UnsafeEnvironment, refusal.ExitCode);
        Assert.Contains(above, refusal.Message);
        Assert.Contains("chmod go-w", refusal.Message);
    }

    [Fact]
    public void A_folder_above_with_the_sticky_bit_is_accepted()
    {
        var above = Directory.CreateDirectory(_directory.PathOf("above")).FullName;
        var folder = Directory.CreateDirectory(Path.Combine(above, "bin")).FullName;
        File.SetUnixFileMode(folder, Private);
        File.SetUnixFileMode(above, Private | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute | UnixFileMode.StickyBit);

        WriteAccess.RequireExclusiveChain(folder);
    }

    [Fact]
    public async Task A_folder_above_with_an_acl_for_another_user_is_refused()
    {
        var above = Directory.CreateDirectory(_directory.PathOf("above")).FullName;
        var folder = Directory.CreateDirectory(Path.Combine(above, "bin")).FullName;
        File.SetUnixFileMode(folder, Private);
        File.SetUnixFileMode(above, Private);
        Assert.SkipUnless(await SetAclAsync(above, $"u:{Stranger}:rwx"), "This machine cannot set an ACL here");

        var refusal = Assert.Throws<CommandException>(() => WriteAccess.RequireExclusiveChain(folder));

        Assert.Contains(above, refusal.Message);
    }

    [Fact]
    public void The_folders_above_are_those_of_the_real_place_and_not_of_the_link()
    {
        var open = Directory.CreateDirectory(_directory.PathOf("open")).FullName;
        var folder = Directory.CreateDirectory(Path.Combine(open, "bin")).FullName;
        File.SetUnixFileMode(folder, Private);
        File.SetUnixFileMode(open, Private | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute);
        var safe = Directory.CreateDirectory(_directory.PathOf("safe")).FullName;
        File.SetUnixFileMode(safe, Private);
        var link = Path.Combine(safe, "link");
        Directory.CreateSymbolicLink(link, folder);

        var refusal = Assert.Throws<CommandException>(() => WriteAccess.RequireExclusiveChain(link));

        Assert.Contains(open, refusal.Message);
    }

    /// <summary>The link leads to a safe place today. Whoever can change the folder that holds it decides where it leads tomorrow.</summary>
    [Fact]
    public void A_link_in_a_folder_that_others_can_change_is_refused_although_it_leads_to_a_safe_place()
    {
        var safe = Directory.CreateDirectory(_directory.PathOf("safe", "bin")).FullName;
        File.SetUnixFileMode(safe, Private);
        var open = Directory.CreateDirectory(_directory.PathOf("open")).FullName;
        File.SetUnixFileMode(open, Private | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute);
        var link = Path.Combine(open, "link");
        Directory.CreateSymbolicLink(link, safe);

        WriteAccess.RequireExclusiveChain(safe);
        var refusal = Assert.Throws<CommandException>(() => WriteAccess.RequireExclusiveChain(link));

        Assert.Contains(open, refusal.Message);
    }

    [Fact]
    public void Links_that_only_this_user_can_replace_are_followed()
    {
        var safe = Directory.CreateDirectory(_directory.PathOf("home", "elsewhere", "bin")).FullName;
        File.SetUnixFileMode(safe, Private);
        var holder = Directory.CreateDirectory(_directory.PathOf("home", ".local")).FullName;
        Directory.CreateSymbolicLink(Path.Combine(holder, "second"), "../elsewhere/bin");
        var link = Path.Combine(holder, "bin");
        Directory.CreateSymbolicLink(link, "second");
        WriteAccess.RequireExclusiveChain(link);

        // Only its owner can replace an entry of such a folder.
        File.SetUnixFileMode(holder, Private | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute | UnixFileMode.StickyBit);
        WriteAccess.RequireExclusiveChain(link);
    }

    [Fact]
    public void A_link_that_leads_to_itself_is_not_followed_forever()
    {
        var link = _directory.PathOf("link");
        Directory.CreateSymbolicLink(link, link);

        Assert.Throws<IOException>(() => WriteAccess.RequireExclusiveChain(link));
        Assert.Throws<IOException>(() => PathLookup.Of(link));
    }

    [Fact]
    public void A_link_on_the_way_of_another_link_is_followed_with_the_same_care()
    {
        var safe = Directory.CreateDirectory(_directory.PathOf("safe", "bin")).FullName;
        File.SetUnixFileMode(safe, Private);
        var open = Directory.CreateDirectory(_directory.PathOf("open")).FullName;
        File.SetUnixFileMode(open, Private | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute);
        Directory.CreateSymbolicLink(Path.Combine(open, "second"), Path.GetDirectoryName(safe)!);
        var first = _directory.PathOf("first");
        Directory.CreateSymbolicLink(first, "open/second/bin");

        var refusal = Assert.Throws<CommandException>(() => WriteAccess.RequireExclusiveChain(first));

        Assert.Contains(open, refusal.Message);
    }

    [Fact]
    public void A_folder_that_a_link_enters_and_leaves_again_counts_as_well()
    {
        var safe = Directory.CreateDirectory(_directory.PathOf("safe")).FullName;
        File.SetUnixFileMode(safe, Private);
        var open = Directory.CreateDirectory(_directory.PathOf("open")).FullName;
        Directory.CreateDirectory(Path.Combine(open, "inner"));
        File.SetUnixFileMode(open, Private | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute);
        var link = _directory.PathOf("link");
        Directory.CreateSymbolicLink(link, "open/inner/../../safe");

        var refusal = Assert.Throws<CommandException>(() => WriteAccess.RequireExclusiveChain(link));

        Assert.Contains(open, refusal.Message);
    }

    /// <summary>The system looks up the two dots in that folder, so whoever replaces it decides where they lead.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_folder_that_is_only_left_again_counts_as_well(bool behindLink)
    {
        var safe = Directory.CreateDirectory(_directory.PathOf("safe")).FullName;
        File.SetUnixFileMode(safe, Private);
        var open = Directory.CreateDirectory(_directory.PathOf("open")).FullName;
        File.SetUnixFileMode(open, Private | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute);
        var path = $"{open}/../safe";
        if (behindLink)
        {
            path = _directory.PathOf("link");
            Directory.CreateSymbolicLink(path, "open/../safe");
        }

        Assert.Contains(open, PathLookup.Of(path).Folders);
        var refusal = Assert.Throws<CommandException>(() => WriteAccess.RequireExclusiveChain(path));

        Assert.Contains(open, refusal.Message);
        File.SetUnixFileMode(open, Private);
        WriteAccess.RequireExclusiveChain(path);
    }

    /// <summary>In such a folder only its owner can replace an entry, so the owner of a link there decides where it leads.</summary>
    [Fact]
    public void A_link_of_somebody_else_in_a_folder_for_everybody_is_refused()
    {
        Assert.SkipWhen(Environment.IsPrivilegedProcess, "A link of root is trusted by everybody");
        var link = $"/tmp/tdkd-link-{Guid.NewGuid():N}";
        Directory.CreateSymbolicLink(link, "/usr");
        try
        {
            // The link is named where it really is, and /tmp leads to /private/tmp on macOS.
            var real = Path.Combine(Directory.ResolveLinkTarget("/tmp", returnFinalTarget: true)?.FullName ?? "/tmp", Path.GetFileName(link));
            Assert.Null(WriteAccess.FindChangeable(link, UnixFile.CurrentUser));
            Assert.Equal(real, WriteAccess.FindChangeable(link, Stranger));
        }
        finally
        {
            File.Delete(link);
        }
    }

    /// <summary>Systems reach some of their own folders through links, and so do some users their home folder.</summary>
    [Fact]
    public void Links_of_the_system_and_a_home_folder_behind_a_link_are_accepted()
    {
        string[] ofTheSystem = OperatingSystem.IsMacOS() ? ["/etc/hosts", "/var/db"] : ["/bin/sh", "/lib"];
        Assert.All(ofTheSystem, path => Assert.Null(WriteAccess.FindChangeableByOthersThanRoot(path)));

        // On macOS this name is a link itself.
        var temporary = Directory.CreateDirectory($"/tmp/tdkd-folder-{Guid.NewGuid():N}").FullName;
        try
        {
            File.SetUnixFileMode(temporary, Private);
            WriteAccess.RequireExclusiveChain(temporary);

            var programs = Directory.CreateDirectory(Path.Combine(temporary, "disk", "sample", ".local", "bin")).FullName;
            File.SetUnixFileMode(programs, Private);
            Directory.CreateSymbolicLink(Path.Combine(temporary, "home"), Path.Combine(temporary, "disk"));
            WriteAccess.RequireExclusiveChain(Path.Combine(temporary, "home", "sample", ".local", "bin"));
        }
        finally
        {
            Directory.Delete(temporary, recursive: true);
        }
    }

    [Fact]
    public void A_folder_in_a_normal_place_is_accepted()
    {
        var folder = Directory.CreateDirectory(_directory.PathOf("home", ".local", "bin")).FullName;
        File.SetUnixFileMode(folder, Private);

        WriteAccess.RequireExclusiveChain(folder);
    }

    private static byte[] Acl(params (ushort Tag, ushort Permissions, uint Id)[] entries)
    {
        var bytes = new byte[4 + 8 * entries.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, 2);
        for (var index = 0; index < entries.Length; index++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(4 + 8 * index), entries[index].Tag);
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(6 + 8 * index), entries[index].Permissions);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8 + 8 * index), entries[index].Id);
        }

        return bytes;
    }

    private static async Task<bool> SetAclAsync(string path, string entry)
    {
        if (!OperatingSystem.IsLinux() || InstallProgram("setfacl") is not { } setfacl)
        {
            return false;
        }

        var result = await ProcessRunner.RunAsync(setfacl, ["-m", entry, path]);
        return result.ExitCode == 0;
    }

    private static string? InstallProgram(string name) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Select(folder => Path.Combine(folder, name))
            .FirstOrDefault(File.Exists);
}
