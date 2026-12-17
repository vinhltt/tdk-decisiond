using System.Text;
using Tdkd.Broker.Commands;
using Tdkd.Broker.Platform.Linux;

namespace Tdkd.Broker.Tests.Platform.Linux;

public class SystemProgramTests
{
    public SystemProgramTests() => Assert.SkipUnless(OperatingSystem.IsLinux(), "Runs programs of a Linux system");

    [Fact]
    public void Input_and_output_go_through_pipes()
    {
        var result = SystemProgram.Run("cat", [], "sample"u8);

        Assert.True(result.Succeeded);
        Assert.Equal("sample", Encoding.UTF8.GetString(result.Output));
    }

    [Fact]
    public void Nothing_of_the_callers_environment_reaches_the_program()
    {
        var result = SystemProgram.Run("env", []);

        Assert.Equal(
            ["LC_ALL=C", "PATH=/usr/bin:/usr/sbin:/bin:/sbin"],
            Encoding.UTF8.GetString(result.Output).Split('\n', StringSplitOptions.RemoveEmptyEntries).Order());
    }

    [Fact]
    public void A_failure_names_the_program_and_what_it_said()
    {
        var failed = Assert.Throws<CommandException>(() => SystemProgram.Require("ls", "/sample-missing"));

        Assert.Contains("'ls /sample-missing' failed with exit code", failed.Message);
        Assert.Contains("No such file", failed.Message);
    }

    [Fact]
    public void A_missing_program_is_named()
    {
        Assert.Null(SystemProgram.Find("sample-missing"));
        Assert.Contains(
            "sample-missing", Assert.Throws<CommandException>(() => SystemProgram.Run("sample-missing", [])).Message);
    }

    [Fact]
    public void A_program_that_does_not_end_is_stopped() => Assert.Contains(
        "did not end in time",
        Assert.Throws<CommandException>(
            () => SystemProgram.Run("sleep", ["60"], timeout: TimeSpan.FromMilliseconds(100))).Message);

    [Fact]
    public void A_program_that_ignores_its_input_is_no_failure() =>
        Assert.True(SystemProgram.Run("true", [], new byte[1024 * 1024]).Succeeded);
}
