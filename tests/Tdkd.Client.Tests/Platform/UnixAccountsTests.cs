using Tdkd.Client.Platform;
using Tdkd.TestSupport;

namespace Tdkd.Client.Tests.Platform;

public class UnixAccountsTests
{
    private const string Passwd =
        """
        root:x:0:0:root:/root:/bin/bash
        # a comment
        sample:x:1000:1000:Sample,,,:/home/sample:/bin/bash
        _tdkd:x:990:980::/var/lib/tdkd:/usr/sbin/nologin
        broken line
        sample:x:1001:1001::/home/other:/bin/sh
        """;

    private const string Group =
        """
        root:x:0:
        sudo:x:27:sample
        docker:x:998:other,sample
        lxd:x:112:
        audio:x:29:other
        sample:x:1000:
        broken
        """;

    private static readonly UnixAccounts Accounts = new(Passwd, Group);

    [Fact]
    public void Finds_a_user_by_name_and_keeps_the_first_entry()
    {
        Assert.Equal(990u, Accounts.FindUserId("_tdkd"));
        Assert.Equal(1000u, Accounts.FindUserId("sample"));
        Assert.Null(Accounts.FindUserId("missing"));
    }

    [Fact]
    public void Groups_come_from_the_session_and_from_the_member_lists()
    {
        Assert.Equal(["sudo", "docker", "lxd", "sample"], Accounts.GroupsOf(1000, [1000, 112]));
    }

    [Fact]
    public void A_user_without_an_entry_still_has_the_groups_of_the_session()
    {
        Assert.Equal(["lxd"], Accounts.GroupsOf(5000, [5000, 112]));
    }

    [Fact]
    public void Unreadable_files_mean_no_names()
    {
        var accounts = new UnixAccounts(null, null);

        Assert.Null(accounts.FindUserId("root"));
        Assert.Empty(accounts.GroupsOf(0, [0]));
    }

    [Fact]
    public async Task This_process_has_the_ids_that_the_id_command_prints()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Linux and macOS only");
            return;
        }

        var system = new UnixSystem();

        var user = await ProcessRunner.RunAsync("id", ["-u"]);
        var groups = await ProcessRunner.RunAsync("id", ["-G"]);

        Assert.Equal(user.StandardOutput.Trim(), $"{system.UserId}");
        var printed = groups.StandardOutput
            .Split((char[])[' ', '\n'], StringSplitOptions.RemoveEmptyEntries).Select(uint.Parse).ToHashSet();
        if (OperatingSystem.IsMacOS())
        {
            // The plain call returns at most 16 groups there, while the command prints all of them.
            Assert.Subset(printed, system.GroupIds.ToHashSet());
            return;
        }

        Assert.Equal(printed.Order(), system.GroupIds.Distinct().Order());
    }
}
