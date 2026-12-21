using System.Runtime.Versioning;
using Tdkd.Broker.Commands;
using Tdkd.Broker.Platform;
using Tdkd.Contracts;
using Tdkd.TestSupport;

namespace Tdkd.Broker.Tests.Platform;

[UnsupportedOSPlatform("windows")]
public sealed class UnixServiceRuntimeTests : IDisposable
{
    private readonly TemporaryDirectory _directory = new();

    public UnixServiceRuntimeTests() => Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows keeps this list in another way");

    public void Dispose() => _directory.Dispose();

    [Fact]
    public void A_list_that_somebody_other_than_root_can_write_is_refused()
    {
        Assert.SkipWhen(Environment.IsPrivilegedProcess, "Files of this user belong to root");
        var list = _directory.PathOf("allowed-users");
        File.WriteAllText(list, "1000\n");

        var refused = Assert.Throws<CommandException>(() => UnixServiceRuntime.ReadAllowedUsers(list));

        Assert.Equal(ExitCodes.UnsafeEnvironment, refused.ExitCode);
    }

    [Fact]
    public void A_missing_list_is_refused_with_what_to_do()
    {
        var refused = Assert.Throws<CommandException>(
            () => UnixServiceRuntime.ReadAllowedUsers(_directory.PathOf("allowed-users")));

        Assert.Contains("No such file", refused.Message);
        Assert.Contains(ServicePlatform.AdministratorCommand("service install --user"), refused.Message);
    }
}
