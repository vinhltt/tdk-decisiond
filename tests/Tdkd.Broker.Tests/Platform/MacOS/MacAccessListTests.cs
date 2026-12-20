using System.Runtime.Versioning;
using Tdkd.Broker.Commands;
using Tdkd.Broker.Platform.MacOS;
using Tdkd.Broker.Update;
using Tdkd.Contracts;
using Tdkd.TestSupport;

namespace Tdkd.Broker.Tests.Platform.MacOS;

public class MacAccessListTests
{
    private const uint User = 501;
    private const string Id = "ABCDEFAB-CDEF-ABCD-EFAB-CDEF0000000C";

    [Theory]
    [InlineData($"group:{Id}:everyone:12:deny:delete", false)]
    [InlineData($"group:{Id}:everyone:12:deny,file_inherit:write,delete", false)]
    [InlineData($"user:{Id}:other:502:allow:read,execute,readattr,readextattr,readsecurity", false)]
    [InlineData($"user:{Id}:other:502:allow:read,write", true)]
    [InlineData($"user:{Id}:other:502:allow,file_inherit,directory_inherit:list,add_file,search", true)]
    [InlineData($"user:{Id}:other:502:allow:delete_child", true)]
    [InlineData($"user:{Id}:other:502:allow:writesecurity", true)]
    [InlineData($"user:{Id}:other:502:allow:chown", true)]
    [InlineData($"user:{Id}:other:502:allow:sample_new_right", true)]
    [InlineData($"user:{Id}:sample:501:allow:read,write", false)]
    [InlineData($"user:{Id}:root:0:allow:write", false)]
    [InlineData($"group:{Id}:wheel:0:allow:write", true)]
    [InlineData($"group:{Id}:wheel:0:allow:delete_child", true)]
    [InlineData($"group:{Id}:wheel:0:deny:write", false)]
    [InlineData($"group:{Id}:sample:501:allow:write", true)]
    [InlineData($"group:{Id}:everyone:12:allow:append", true)]
    [InlineData($"user:{Id}:::allow:write", true)]
    [InlineData("sample", true)]
    [InlineData("", false)]
    public void Only_an_entry_that_lets_somebody_else_change_the_file_counts(string entry, bool expected) =>
        Assert.Equal(expected, MacAccessList.AllowsChangeBy($"!#acl 1\n{entry}\n", User));

    /// <summary>For a folder with secrets, reading is as bad as changing.</summary>
    [Theory]
    [InlineData($"group:{Id}:everyone:12:deny:read,write", false)]
    [InlineData($"user:{Id}:other:502:allow:read", true)]
    [InlineData($"group:{Id}:everyone:12:allow,file_inherit,directory_inherit:list,search,read", true)]
    [InlineData($"user:{Id}:sample:501:allow:read", false)]
    [InlineData($"user:{Id}:root:0:allow:read", false)]
    [InlineData($"group:{Id}:wheel:0:allow:read", true)]
    [InlineData($"group:{Id}:sample:501:allow:read", true)]
    [InlineData("sample", true)]
    [InlineData("", false)]
    public void Any_right_of_somebody_else_counts_for_what_only_the_owner_may_read(string entry, bool expected) =>
        Assert.Equal(expected, MacAccessList.AllowsAnythingTo($"!#acl 1\n{entry}\n", User));

    [Fact]
    public void One_bad_entry_among_harmless_ones_is_found() => Assert.True(MacAccessList.AllowsChangeBy(
        $"!#acl 1\ngroup:{Id}:everyone:12:deny:delete\nuser:{Id}:other:502:allow:write\n", User));

    [Fact]
    public void An_admitted_user_gets_an_entry_with_both_numbers() => Assert.Equal(
        $"user:{Id}::501:allow:read,write\n", MacAccessList.Entry(User, Guid.Parse(Id)));

    /// <summary>With the lists as the system writes them.</summary>
    [Fact]
    [SupportedOSPlatform("macos")]
    public async Task A_folder_that_a_list_opens_for_others_is_refused()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "Access lists in this form exist on macOS");
        using var directory = new TemporaryDirectory();
        var folder = Directory.CreateDirectory(
            directory.PathOf("bin"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute).FullName;

        WriteAccess.RequireExclusive(folder);
        await ChangeAsync("+a", "everyone deny delete");
        await ChangeAsync("+a", "everyone allow list,search");
        await ChangeAsync("+a", $"{Environment.UserName} allow add_file,delete");
        WriteAccess.RequireExclusive(folder);
        await ChangeAsync("+a", "everyone allow add_file");

        var refusal = Assert.Throws<CommandException>(() => WriteAccess.RequireExclusive(folder));
        Assert.Equal(ExitCodes.UnsafeEnvironment, refusal.ExitCode);
        Assert.Contains("chmod -N", refusal.Message);

        // What the message says. Otherwise nobody could delete the folder either.
        await ChangeAsync("-N");
        WriteAccess.RequireExclusive(folder);

        async Task ChangeAsync(params string[] change)
        {
            var changed = await ProcessRunner.RunAsync("/bin/chmod", [.. change, folder]);
            Assert.True(changed.ExitCode == 0, changed.StandardError);
        }
    }

    [Fact]
    [SupportedOSPlatform("macos")]
    public async Task An_admitted_user_is_on_the_list_of_the_file()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "Access lists in this form exist on macOS");
        using var directory = new TemporaryDirectory();
        var file = directory.PathOf("sample");
        await File.WriteAllTextAsync(file, "sample", TestContext.Current.CancellationToken);

        Assert.True(MacAccessList.TryAdmit(file, [0]));

        var shown = await ProcessRunner.RunAsync("/bin/ls", ["-le", file]);
        Assert.Contains("user:root allow read,write", shown.StandardOutput);
    }
}
