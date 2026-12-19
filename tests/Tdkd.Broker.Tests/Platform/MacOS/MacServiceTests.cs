using System.Runtime.Versioning;
using Tdkd.Broker.Commands;
using Tdkd.Broker.Platform;
using Tdkd.Broker.Platform.MacOS;
using Tdkd.Contracts;
using Tdkd.TestSupport;

namespace Tdkd.Broker.Tests.Platform.MacOS;

/// <summary>The parts of the service for macOS that need no rights. The tests of the installed service cover the rest.</summary>
[SupportedOSPlatform("macos")]
public sealed class MacServiceTests : IDisposable
{
    private readonly TemporaryDirectory _directory = new();

    public MacServiceTests() => Assert.SkipUnless(OperatingSystem.IsMacOS(), "launchd exists on macOS");

    public void Dispose() => _directory.Dispose();

    [Fact]
    public void Every_account_is_found_by_name_and_by_number()
    {
        Assert.Equal(new UnixAccount("root", 0, 0), MacAccounts.Find("root"));
        Assert.Equal("root", MacAccounts.Find(0)?.Name);
        Assert.Equal(MacAccounts.Find(Environment.UserName), MacAccounts.Find(UnixIdentity.RealUserId));
        Assert.Null(MacAccounts.Find("sample-missing"));
        Assert.Null(MacAccounts.Find(3_999_999_999));
    }

    [Fact]
    public void A_person_cannot_start_the_service_by_hand()
    {
        var refused = Assert.Throws<CommandException>(new LaunchdServiceRuntime().RequireServiceProcess);

        Assert.Equal(ExitCodes.UnsafeEnvironment, refused.ExitCode);
        Assert.Contains("Only launchd runs this command", refused.Message);
    }

    [Theory]
    [InlineData(1024 * 1024, 1024 * 1024)]
    [InlineData(1024 * 1024 + 1, 0)]
    public void A_log_that_grew_too_long_starts_again(int before, int after)
    {
        var log = _directory.PathOf("service.log");
        File.WriteAllBytes(log, new byte[before]);

        LaunchdServiceRuntime.ShortenLog(log);

        Assert.Equal(after, new FileInfo(log).Length);
    }
}
