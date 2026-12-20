using System.Runtime.Versioning;
using Tdkd.Broker.Commands;
using Tdkd.Broker.Platform.Windows;
using Tdkd.Contracts;
using Tdkd.TestSupport;

namespace Tdkd.Broker.Tests.Platform.Windows;

/// <summary>What the service and its commands refuse before they change anything on this machine.</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsServiceTests : IDisposable
{
    private readonly TemporaryDirectory _directory = new();

    public WindowsServiceTests() => Assert.SkipUnless(OperatingSystem.IsWindows(), "The service of Windows");

    public void Dispose() => _directory.Dispose();

    [Fact]
    public void A_person_cannot_start_the_service_by_hand()
    {
        var refused = Assert.Throws<CommandException>(new WindowsServiceRuntime().RequireServiceProcess);

        Assert.Equal(ExitCodes.UnsafeEnvironment, refused.ExitCode);
        Assert.Contains("Only the service manager of Windows runs this command", refused.Message);
    }

    [Fact]
    public void A_list_that_its_own_user_can_change_is_refused()
    {
        var list = _directory.PathOf("allowed-users");
        File.WriteAllText(list, "S-1-5-21-1-2-3-1001 sample\n");

        var refused = Assert.Throws<CommandException>(() => WindowsServiceRuntime.ReadAllowedUsers(list));

        Assert.Equal(ExitCodes.UnsafeEnvironment, refused.ExitCode);
    }

    [Fact]
    public void A_missing_list_is_refused_with_what_to_do()
    {
        var refused = Assert.Throws<CommandException>(
            () => WindowsServiceRuntime.ReadAllowedUsers(_directory.PathOf("allowed-users")));

        Assert.Contains("service install --user", refused.Message);
    }

    [Fact]
    public void A_program_outside_the_folder_of_the_computer_never_becomes_the_service()
    {
        var program = _directory.PathOf("tdkd-broker.exe");

        foreach (var command in new Action[]
        {
            () => new WindowsServiceManager().RequireTrustedProgram(program),
            () => new WindowsServiceManager().Install(program, []),
        })
        {
            var refused = Assert.Throws<CommandException>(command);

            Assert.Equal(ExitCodes.InvalidUsage, refused.ExitCode);
            Assert.Contains($"Do not run {program} as administrator", refused.Message);
            Assert.Contains("'-System'", refused.Message);
        }
    }

    [Theory]
    [InlineData("service", "run")]
    public void Only_the_exact_command_is_taken_for_the_service(params string[] arguments)
    {
        Assert.True(WindowsServiceHost.IsStartedBy(arguments));
        Assert.False(WindowsServiceHost.IsStartedBy([.. arguments, "--help"]));
        Assert.False(WindowsServiceHost.IsStartedBy(["service"]));
        Assert.False(WindowsServiceHost.IsStartedBy([]));
    }
}
