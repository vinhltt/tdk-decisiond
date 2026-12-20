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

    [Theory]
    [InlineData(OsFamily.Linux, "sudo systemctl restart tdkd-broker")]
    [InlineData(OsFamily.MacOS, "sudo /opt/tdkd/bin/tdkd-broker service install")]
    [InlineData(OsFamily.Windows, "Restart-Service tdkd-broker")]
    public void The_command_that_starts_the_service_again_fits_the_system(OsFamily os, string command) =>
        Assert.Equal(command, ServicePaths.RestartCommandFor(os));

    [Theory]
    [InlineData(OsFamily.Linux, "sudo tdkd-broker key list")]
    [InlineData(OsFamily.MacOS, "sudo /opt/tdkd/bin/tdkd-broker key list")]
    public void A_command_for_an_administrator_names_the_program_of_the_service(OsFamily os, string command) =>
        Assert.Equal(command, ServicePaths.AdministratorCommandFor(os, "key list"));

    /// <summary>Only Windows itself knows its folder for programs, so elsewhere the beginning of the path is empty.</summary>
    [Fact]
    public void A_command_for_an_administrator_of_Windows_is_one_for_PowerShell()
    {
        var programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);

        Assert.Equal(!OperatingSystem.IsWindows(), programs.Length == 0);
        Assert.Equal(
            $"""& "{programs}\tdkd\tdkd-broker.exe" key list""",
            ServicePaths.AdministratorCommandFor(OsFamily.Windows, "key list"));
    }

    [Fact]
    public void The_data_is_apart_from_what_everyone_may_read() => Assert.All(
        Enum.GetValues<OsFamily>(),
        os => Assert.NotEqual(ServicePaths.For(os).SettingsDirectory, ServicePaths.For(os).DataDirectory));
}
