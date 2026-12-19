using System.Runtime.Versioning;
using Tdkd.Client.Platform;

namespace Tdkd.Client.Tests.Platform;

[UnsupportedOSPlatform("windows")]
public class UnixSystemTests
{
    public UnixSystemTests() => Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows has no numbers for its users");

    /// <summary>On macOS the user who runs the tests is in no file, like the account of the broker service.</summary>
    [Fact]
    public void Every_user_of_this_machine_is_found_by_name()
    {
        var system = new UnixSystem();

        Assert.Equal(0u, system.FindUserId("root"));
        Assert.Null(system.FindUserId("sample-missing"));
        Assert.SkipWhen(
            OperatingSystem.IsLinux() && system.ReadAccounts().FindUserId(Environment.UserName) is null,
            "The user of this test comes from a directory service, which the client does not ask on Linux");
        Assert.Equal(system.UserId, system.FindUserId(Environment.UserName));
    }
}
