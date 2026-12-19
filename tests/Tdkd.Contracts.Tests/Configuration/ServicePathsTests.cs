using Tdkd.Contracts.Configuration;
using Tdkd.Contracts.Protocol;

namespace Tdkd.Contracts.Tests.Configuration;

public class ServicePathsTests
{
    [Theory]
    [InlineData(OsFamily.Linux, "/etc/tdkd", "/var/lib/tdkd", "/run/tdkd")]
    [InlineData(
        OsFamily.MacOS, "/Library/Application Support/tdkd", "/Library/Application Support/tdkd/data",
        "/Library/Application Support/tdkd/run")]
    public void Every_system_has_fixed_folders(OsFamily os, string settings, string data, string runtime) =>
        Assert.Equal(new ServicePaths(settings, data, runtime), ServicePaths.For(os));

    [Theory]
    [InlineData(OsFamily.Linux)]
    [InlineData(OsFamily.MacOS)]
    public void The_socket_of_the_service_is_in_its_runtime_folder(OsFamily os) =>
        Assert.Equal($"{ServicePaths.For(os).RuntimeDirectory}/broker.sock", BrokerAddress.ForService(os).Location);

    [Fact]
    public void The_data_is_apart_from_what_everyone_may_read() => Assert.All(
        Enum.GetValues<OsFamily>(),
        os => Assert.NotEqual(ServicePaths.For(os).SettingsDirectory, ServicePaths.For(os).DataDirectory));
}
