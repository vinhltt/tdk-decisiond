using Tdkd.Client.Platform;
using Tdkd.Client.Profiles;
using Tdkd.TestSupport;

namespace Tdkd.Client.Tests.Profiles;

public sealed class FileOwnerTests : IDisposable
{
    private readonly TemporaryDirectory _folder = new();

    public void Dispose() => _folder.Dispose();

    [Fact]
    public void A_file_and_a_folder_of_this_user_and_those_of_root_are_trusted()
    {
        var file = _folder.PathOf("sample.txt");
        File.WriteAllText(file, "sample");

        Assert.True(FileOwner.IsThisUserOrRoot(file));
        Assert.True(FileOwner.IsThisUserOrRoot(_folder.Root));
        Assert.True(FileOwner.IsThisUserOrRoot(Path.GetPathRoot(_folder.Root)!));
    }

    [Fact]
    public void The_owner_of_a_link_is_read_and_not_the_owner_of_its_target()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Windows has no such numbers");
            return;
        }

        File.CreateSymbolicLink(_folder.PathOf("link"), "/");
        File.CreateSymbolicLink(_folder.PathOf("dangling"), _folder.PathOf("missing"));

        Assert.Equal(new UnixSystem().UserId, FileOwner.Find(_folder.PathOf("link")));
        Assert.Equal(new UnixSystem().UserId, FileOwner.Find(_folder.PathOf("dangling")));
        Assert.Equal(0u, FileOwner.Find("/"));
    }

    [Fact]
    public void A_path_that_cannot_be_examined_is_not_trusted()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows has no such numbers");

        Assert.False(FileOwner.IsThisUserOrRoot(_folder.PathOf("missing")));
    }
}
