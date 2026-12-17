using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Text;
using Tdkd.Broker.Commands;
using Tdkd.Broker.Platform.Linux;
using Tdkd.Contracts;
using Tdkd.TestSupport;

namespace Tdkd.Broker.Tests.Platform.Linux;

[SupportedOSPlatform("linux")]
public sealed class SystemdServiceRuntimeTests : IDisposable
{
    private readonly TemporaryDirectory _directory = new();

    public SystemdServiceRuntimeTests() => Assert.SkipUnless(OperatingSystem.IsLinux(), "systemd exists on Linux");

    public void Dispose() => _directory.Dispose();

    [Fact]
    public void A_person_cannot_start_the_service_by_hand()
    {
        var refused = Assert.Throws<CommandException>(new SystemdServiceRuntime().RequireServiceProcess);

        Assert.Equal(ExitCodes.UnsafeEnvironment, refused.ExitCode);
        Assert.Contains("Only systemd runs this command", refused.Message);
    }

    [Fact]
    public void A_list_that_somebody_other_than_root_can_write_is_refused()
    {
        Assert.SkipWhen(Environment.IsPrivilegedProcess, "Files of this user belong to root");
        var list = _directory.PathOf("allowed-users");
        File.WriteAllText(list, "1000\n");

        var refused = Assert.Throws<CommandException>(() => SystemdServiceRuntime.ReadAllowedUsers(list));

        Assert.Equal(ExitCodes.UnsafeEnvironment, refused.ExitCode);
    }

    [Fact]
    public void A_missing_list_is_refused_with_what_to_do()
    {
        var refused = Assert.Throws<CommandException>(
            () => SystemdServiceRuntime.ReadAllowedUsers(_directory.PathOf("allowed-users")));

        Assert.Contains("sudo tdkd-broker service install --user", refused.Message);
    }

    [Fact]
    public void Systemd_hears_one_word_at_the_address_it_gave()
    {
        var path = _directory.PathOf("notify");
        using var receiver = new Socket(AddressFamily.Unix, SocketType.Dgram, ProtocolType.Unspecified) { ReceiveTimeout = 5000 };
        receiver.Bind(new UnixDomainSocketEndPoint(path));

        SystemdNotification.Ready(path);

        var buffer = new byte[64];
        Assert.Equal("READY=1", Encoding.ASCII.GetString(buffer, 0, receiver.Receive(buffer)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("sample")]
    [InlineData("/sample-missing/notify")]
    public void Without_an_address_the_service_does_not_go_on(string? address) =>
        Assert.Throws<CommandException>(() => SystemdNotification.Ready(address));
}
