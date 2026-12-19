using System.Net.Sockets;
using System.Runtime.Versioning;
using Tdkd.Broker.Daemon;
using Tdkd.Broker.Platform.Linux;
using Tdkd.TestSupport;

namespace Tdkd.Broker.Tests.Platform.Linux;

public class SocketAccessListTests
{
    [Fact]
    [SupportedOSPlatform("linux")]
    public void Entries_are_in_the_order_the_kernel_requires()
    {
        var list = SocketAccessList.Encode([1001, 1000]);

        Assert.Equal(
            "02000000" + "01000600FFFFFFFF" + "02000600E8030000" + "02000600E9030000" + "04000000FFFFFFFF"
                + "10000600FFFFFFFF" + "20000000FFFFFFFF",
            Convert.ToHexString(list));
    }

    [Fact]
    [SupportedOSPlatform("linux")]
    public void A_socket_takes_the_list_and_stays_closed_to_everybody_else()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Access lists in this form exist on Linux");
        using var directory = new TemporaryDirectory();
        var path = directory.PathOf("broker.sock");
        using var socket = BrokerSocket.BindInSharedDirectory(path);

        Assert.SkipUnless(SocketAccessList.TryAdmit(path, [4711]), "This file system has no access lists");

        // The bits of the group now show the most that any named user may do; everybody else still has none.
        Assert.Equal(
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.GroupWrite,
            File.GetUnixFileMode(path));
    }
}
