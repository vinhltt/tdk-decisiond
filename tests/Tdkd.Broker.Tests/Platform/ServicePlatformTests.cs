using System.Runtime.Versioning;
using Tdkd.Broker.Commands;
using Tdkd.Broker.Platform;
using Tdkd.Broker.Update;
using Tdkd.Contracts;
using Tdkd.TestSupport;

namespace Tdkd.Broker.Tests.Platform;

public class ServicePlatformTests
{
    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void A_root_command_refuses_a_program_in_a_folder_below_one_that_others_can_change()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows decides this by its own lists");
        using var directory = new TemporaryDirectory();
        const UnixFileMode own = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        var open = Directory.CreateDirectory(directory.PathOf("open"), own).FullName;
        File.SetUnixFileMode(open, own | UnixFileMode.OtherWrite);
        var program = Path.Combine(Directory.CreateDirectory(Path.Combine(open, "bin"), own).FullName, "tdkd-broker");
        File.WriteAllText(program, "");

        var refused = Assert.Throws<CommandException>(() => ServicePlatform.Manager().RequireTrustedProgram(program));

        Assert.Equal(ExitCodes.UnsafeEnvironment, refused.ExitCode);
        Assert.Contains(program, refused.Message);
        Assert.Contains($"can change {Path.GetDirectoryName(Path.GetDirectoryName(WriteAccess.PhysicalPath(program)))},", refused.Message);
        Assert.Contains($"sudo {ServicePlatform.ProgramFolder}/tdkd-broker", refused.Message);
    }

    /// <summary>Every folder down to the programs of the system belongs to root, so the rule leaves something to run.</summary>
    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void A_program_of_the_system_is_accepted()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows decides this by its own lists");

        ServicePlatform.Manager().RequireTrustedProgram(OperatingSystem.IsMacOS() ? "/usr/bin/env" : "/etc/hostname");
    }

    /// <summary>Other programs of the same user could replace it, and then they would run as root.</summary>
    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void A_root_command_refuses_a_program_of_the_user_who_asks()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows decides this by its own lists");
        Assert.SkipWhen(Environment.IsPrivilegedProcess, "Files of this user belong to root");
        using var directory = new TemporaryDirectory();
        var program = directory.PathOf("tdkd-broker");
        File.WriteAllText(program, "");
        File.SetUnixFileMode(program, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        var refused = Assert.Throws<CommandException>(() => ServicePlatform.Manager().RequireTrustedProgram(program));

        Assert.Equal(ExitCodes.UnsafeEnvironment, refused.ExitCode);
        Assert.Contains($"can change {program},", refused.Message);
    }
}
