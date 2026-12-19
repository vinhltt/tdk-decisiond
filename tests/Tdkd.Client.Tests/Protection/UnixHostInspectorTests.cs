using Tdkd.Client.Platform;
using Tdkd.Client.Protection;

namespace Tdkd.Client.Tests.Protection;

public class UnixHostInspectorTests
{
    private const string Handler = "/proc/sys/fs/binfmt_misc/WSLInterop";
    private const string Release = "/proc/sys/kernel/osrelease";
    private const string WslKernel = "6.6.87.2-microsoft-standard-WSL2\n";
    private const string HandlerOn = "enabled\ninterpreter /init\nflags: PF\noffset 0\nmagic 4d5a\n";

    [Fact]
    public void Reports_the_groups_of_the_user()
    {
        var facts = Inspect(1000, [1000, 112], new()
        {
            ["/etc/passwd"] = "sample:x:1000:1000::/home/sample:/bin/bash\n",
            ["/etc/group"] = "sudo:x:27:sample\nlxd:x:112:\nsample:x:1000:\n",
        });

        Assert.Equal(["sudo", "lxd", "sample"], facts.Groups);
        Assert.False(facts.IsRoot);
        Assert.False(facts.HasWslInterop);
        Assert.Null(facts.IsWindowsAdministrator);
    }

    [Fact]
    public void Recognizes_root()
    {
        Assert.True(Inspect(0, [0], []).IsRoot);
    }

    [Theory]
    [InlineData("6.8.0-31-generic\n", null, null, false)]
    [InlineData("6.8.0-31-generic\n", null, "[interop]\nenabled=true\n", false)]
    [InlineData(WslKernel, HandlerOn, null, true)]
    [InlineData(WslKernel, null, null, true)]
    [InlineData("sample-custom-kernel\n", HandlerOn, null, true)]
    [InlineData(WslKernel, HandlerOn, "[interop]\nenabled=false\n", true)]
    [InlineData(WslKernel, null, "[interop]\nenabled=false\n", false)]
    [InlineData(WslKernel, null, "# sample\n[boot]\nsystemd=true\n[ Interop ]\r\n Enabled = False \r\n", false)]
    [InlineData(WslKernel, "disabled\n", "[interop]\nenabled=false\n", false)]
    [InlineData(WslKernel, null, "[interop]\nappendWindowsPath=false\n", true)]
    [InlineData(WslKernel, null, "[automount]\nenabled=false\n", true)]
    public void Interop_counts_as_off_only_when_it_is_turned_off_and_gone(
        string release, string? handler, string? settings, bool expected)
    {
        var files = new Dictionary<string, string?> { [Release] = release, [Handler] = handler, ["/etc/wsl.conf"] = settings };

        Assert.Equal(expected, Inspect(1000, [1000], files).HasWslInterop);
    }

    private static HostFacts Inspect(uint user, uint[] groups, Dictionary<string, string?> files) =>
        new UnixHostInspector(new FixedSystem(user, groups, files)).Inspect();

    private sealed class FixedSystem(uint user, uint[] groups, Dictionary<string, string?> files) : IUnixSystem
    {
        public uint UserId => user;

        public IReadOnlyList<uint> GroupIds => groups;

        public string? ReadFile(string path) => files.GetValueOrDefault(path);

        public uint? FindUserId(string name) => null;
    }
}
