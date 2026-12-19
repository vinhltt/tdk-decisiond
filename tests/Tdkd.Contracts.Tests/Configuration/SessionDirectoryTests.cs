using System.Globalization;
using System.Runtime.Versioning;
using Tdkd.Contracts.Configuration;
using Tdkd.TestSupport;

namespace Tdkd.Contracts.Tests.Configuration;

[SupportedOSPlatform("linux")]
public sealed class SessionDirectoryTests : IDisposable
{
    private const UnixFileMode Private = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    private readonly TemporaryDirectory _root = new();

    public SessionDirectoryTests() => Assert.SkipUnless(OperatingSystem.IsLinux(), "Only Linux has a folder for each login session");

    public void Dispose() => _root.Dispose();

    [Fact]
    public async Task The_private_folder_of_the_user_is_found()
    {
        var user = await CurrentUserAsync();
        var folder = CreateFolder(user, Private);

        Assert.Equal(folder, SessionDirectory.Find(_root.Root, user));
    }

    [Fact]
    public async Task Without_a_folder_there_is_none() =>
        Assert.Null(SessionDirectory.Find(_root.Root, await CurrentUserAsync()));

    [Theory]
    [InlineData(UnixFileMode.GroupRead)]
    [InlineData(UnixFileMode.GroupExecute)]
    [InlineData(UnixFileMode.OtherWrite)]
    [InlineData(UnixFileMode.OtherExecute)]
    public async Task A_folder_that_others_can_use_is_not_taken(UnixFileMode more)
    {
        var user = await CurrentUserAsync();
        CreateFolder(user, Private | more);

        Assert.Null(SessionDirectory.Find(_root.Root, user));
    }

    [Fact]
    public async Task A_folder_of_another_user_is_not_taken()
    {
        var other = await CurrentUserAsync() + 1;
        CreateFolder(other, Private);

        Assert.Null(SessionDirectory.Find(_root.Root, other));
    }

    [Fact]
    public async Task A_link_is_not_followed()
    {
        var user = await CurrentUserAsync();
        var target = Directory.CreateDirectory(_root.PathOf("target"), Private);
        Directory.CreateSymbolicLink(PathFor(user), target.FullName);

        Assert.Null(SessionDirectory.Find(_root.Root, user));
    }

    [Fact]
    public async Task A_file_is_not_taken()
    {
        var user = await CurrentUserAsync();
        File.WriteAllText(PathFor(user), "");
        File.SetUnixFileMode(PathFor(user), Private);

        Assert.Null(SessionDirectory.Find(_root.Root, user));
    }

    private string CreateFolder(uint user, UnixFileMode mode)
    {
        var folder = Directory.CreateDirectory(PathFor(user)).FullName;
        File.SetUnixFileMode(folder, mode);
        return folder;
    }

    private string PathFor(uint user) => _root.PathOf(user.ToString(CultureInfo.InvariantCulture));

    private static async Task<uint> CurrentUserAsync() =>
        uint.Parse((await ProcessRunner.RunAsync("id", ["-u"])).StandardOutput, CultureInfo.InvariantCulture);
}
