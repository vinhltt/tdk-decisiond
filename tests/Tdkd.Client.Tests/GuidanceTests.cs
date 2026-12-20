using Tdkd.Contracts.Configuration;

namespace Tdkd.Client.Tests;

public class GuidanceTests
{
    [Theory]
    [InlineData(OsFamily.Linux, "'sudo systemctl restart tdkd-broker' in their own terminal,")]
    [InlineData(OsFamily.MacOS, "'sudo /opt/tdkd/bin/tdkd-broker service install' in their own terminal,")]
    [InlineData(OsFamily.Windows, "'Restart-Service tdkd-broker' in a PowerShell that was started with \"Run as administrator\",")]
    public void The_user_learns_where_to_type_what_starts_the_service_again(OsFamily os, string step) =>
        Assert.StartsWith($"Ask the user to run {step} which starts the service again", Guidance.RestartService(os));
}
