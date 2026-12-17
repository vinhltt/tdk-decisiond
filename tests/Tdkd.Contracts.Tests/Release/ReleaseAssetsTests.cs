using Tdkd.Contracts.Release;
using Tdkd.TestSupport;

namespace Tdkd.Contracts.Tests.Release;

public class ReleaseAssetsTests
{
    [Fact]
    public void A_release_has_two_binaries_for_each_platform()
    {
        var names = ReleaseAssets.Platforms
            .SelectMany(platform => new[] { ReleaseAssets.ClientBinary(platform), ReleaseAssets.BrokerBinary(platform) })
            .Order(StringComparer.Ordinal);

        Assert.Equal(
            File.ReadLines(SignatureFixture.ChecksumsFile).Select(line => line.Split("  ")[1]).Order(StringComparer.Ordinal),
            names);
    }

    [Fact]
    public void Only_windows_binaries_have_an_extension()
    {
        Assert.Equal("tdkd-win-x64.exe", ReleaseAssets.ClientBinary("win-x64"));
        Assert.Equal("tdkd-broker-linux-arm64", ReleaseAssets.BrokerBinary("linux-arm64"));
    }

    [Theory]
    [InlineData("linux-musl-x64")] // the runtime identifier of the static build, which is not its asset name
    [InlineData("freebsd-x64")]
    public void A_platform_without_an_asset_is_refused(string platform)
    {
        Assert.Throws<ArgumentException>(() => ReleaseAssets.ClientBinary(platform));
    }

    [Fact]
    public void Tag_is_the_version_with_a_v()
    {
        Assert.Equal("v1.0.0", ReleaseAssets.TagFor("1.0.0"));
    }
}
