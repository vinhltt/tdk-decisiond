using Tdkd.Client.Transport;
using Tdkd.Contracts.Protocol;

namespace Tdkd.Client.Tests.Transport;

public class BrokerTrustTests
{
    private const uint Me = 1000;
    private const uint Service = 990;

    [Theory]
    [InlineData(ProtectionLevel.L1, Me, true)]
    [InlineData(ProtectionLevel.L1, Service, false)]
    [InlineData(ProtectionLevel.L1, 0u, false)]
    [InlineData(ProtectionLevel.L1, 1001u, false)]
    [InlineData(ProtectionLevel.L2, Service, true)]
    [InlineData(ProtectionLevel.L2, 0u, true)]
    [InlineData(ProtectionLevel.L2, Me, false)]
    [InlineData(ProtectionLevel.L2, 1001u, false)]
    public void Each_level_has_its_accounts(ProtectionLevel level, uint listener, bool expected)
    {
        Assert.Equal(expected, new BrokerTrust(Me, Service).Accepts(level, listener, out _));
    }

    [Fact]
    public void Without_a_service_account_only_root_may_serve_the_service_socket()
    {
        var trust = new BrokerTrust(Me, serviceUser: null);

        Assert.True(trust.Accepts(ProtectionLevel.L2, 0, out _));
        Assert.False(trust.Accepts(ProtectionLevel.L2, Service, out _));
    }
}
