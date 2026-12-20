using Tdkd.Client.Protection;
using Tdkd.Contracts.Configuration;
using Tdkd.Contracts.Protocol;

namespace Tdkd.Client.Tests.Protection;

public class ProtectionReportTests
{
    [Fact]
    public void A_plain_account_has_no_warning()
    {
        Assert.Empty(Warnings(OsFamily.Linux, new HostFacts { Groups = ["sample", "audio"] }));
        Assert.Empty(Warnings(OsFamily.Windows, new HostFacts { IsWindowsAdministrator = false }));
    }

    [Theory]
    [InlineData("docker")]
    [InlineData("lxd")]
    public void A_group_that_is_as_good_as_root_makes_the_service_ineffective(string group)
    {
        var warning = Assert.Single(Warnings(OsFamily.Linux, new HostFacts { Groups = ["sample", group] }));

        Assert.Contains(group, warning);
        Assert.Contains("L2 is not effective", warning);
    }

    [Theory]
    [InlineData("sudo")]
    [InlineData("wheel")]
    [InlineData("admin")]
    public void Sudo_makes_the_service_depend_on_the_password(string group)
    {
        var warning = Assert.Single(Warnings(OsFamily.Linux, new HostFacts { Groups = [group] }));

        Assert.Contains("sudo", warning);
        Assert.Contains("only while sudo asks for a password", warning);
    }

    [Fact]
    public void Root_and_WSL_interop_are_warned_about()
    {
        Assert.Contains("runs as root", Assert.Single(Warnings(OsFamily.Linux, new HostFacts { IsRoot = true })));
        Assert.Contains(
            "L2 is not supported", Assert.Single(Warnings(OsFamily.Linux, new HostFacts { HasWslInterop = true })));
    }

    [Fact]
    public void Windows_warns_about_its_user_broker_and_about_administrators()
    {
        var facts = new HostFacts { IsWindowsAdministrator = true };

        Assert.Equal(2, ProtectionReport.Warnings(ProtectionLevel.L1, OsFamily.Windows, facts).Count);
        Assert.Contains("administrator", Assert.Single(Warnings(OsFamily.Windows, facts)));
    }

    /// <summary>The client cannot tell whether the system would let a program read that memory, so it always says so.</summary>
    [Fact]
    public void MacOS_warns_about_its_user_broker_alone()
    {
        var facts = new HostFacts { Groups = ["staff"] };

        var warning = Assert.Single(ProtectionReport.Warnings(ProtectionLevel.L1, OsFamily.MacOS, facts));

        Assert.Contains("L1 is no boundary", warning);
        Assert.Empty(Warnings(OsFamily.MacOS, facts));
        Assert.Empty(ProtectionReport.Warnings(null, OsFamily.MacOS, facts));
        Assert.Empty(ProtectionReport.Warnings(ProtectionLevel.L1, OsFamily.Linux, facts));
    }

    private static IReadOnlyList<string> Warnings(OsFamily os, HostFacts facts) =>
        ProtectionReport.Warnings(ProtectionLevel.L2, os, facts);
}
