using Tdkd.Contracts.Configuration;
using Tdkd.Contracts.Protocol;

namespace Tdkd.Contracts.Tests.Protocol;

public class BrokerAddressTests
{
    [Fact]
    public void Service_is_tried_before_the_user_broker()
    {
        var user = new UserEnvironment(OsFamily.Linux, "/home/sample", "sample",
            name => name == "XDG_RUNTIME_DIR" ? "/run/user/1000" : null);

        Assert.Equal(
            [
                new BrokerAddress(ProtectionLevel.L2, BrokerTransport.UnixSocket, "/run/tdkd/broker.sock"),
                new BrokerAddress(ProtectionLevel.L1, BrokerTransport.UnixSocket, "/run/user/1000/tdkd/broker.sock"),
            ],
            BrokerAddress.Candidates(user));
    }

    [Fact]
    public void Windows_uses_named_pipes()
    {
        var user = new UserEnvironment(OsFamily.Windows, @"C:\Users\sample", "sample", _ => null);

        Assert.Equal(
            [
                new BrokerAddress(ProtectionLevel.L2, BrokerTransport.NamedPipe, "tdkd-broker"),
                new BrokerAddress(ProtectionLevel.L1, BrokerTransport.NamedPipe, "tdkd-broker-sample"),
            ],
            BrokerAddress.Candidates(user));
    }

    [Fact]
    public void Mac_socket_path_fits_the_kernel_limit_for_a_long_user_name()
    {
        // sun_path holds 104 bytes on macOS, including the terminating zero.
        var name = new string('s', 31);
        var user = new UserEnvironment(OsFamily.MacOS, $"/Users/{name}", name, _ => null);

        Assert.InRange(BrokerAddress.ForUser(user).Location.Length, 1, 103);
    }
}
