using System.Runtime.Versioning;
using Tdkd.Client.Platform;

namespace Tdkd.Client.Tests.Platform;

[SupportedOSPlatform("windows")]
public class WindowsServicesTests
{
    public WindowsServicesTests() => Assert.SkipUnless(OperatingSystem.IsWindows(), "Services of Windows");

    [Theory]
    [InlineData("EventLog", true)]
    [InlineData("tdkd-sample", false)]
    public void Every_user_can_see_whether_a_service_is_installed(string name, bool isInstalled) =>
        Assert.Equal(isInstalled, WindowsServices.IsInstalled(name));
}
