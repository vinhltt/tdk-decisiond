using Tdkd.Contracts.Configuration;
using Tdkd.Contracts.Protocol;
using Tdkd.TestSupport;
using Tdkd.TestSupport.Pty;

namespace Tdkd.Broker.Tests.TestSupport;

/// <summary>No test may reach the broker of the person who runs the tests; these tests check the parts that see to it.</summary>
public sealed class LoginSessionTests
{
    private const string Variable = "XDG_RUNTIME_DIR";

    public LoginSessionTests() => Assert.SkipUnless(OperatingSystem.IsLinux(), "Only Linux has a folder for each login session");

    [Fact]
    public async Task This_process_and_its_children_do_not_see_the_session()
    {
        var folder = Environment.GetEnvironmentVariable(Variable)!;
        var child = await ProcessRunner.RunAsync("/bin/sh", ["-c", $"echo ${Variable}"]);

        Assert.StartsWith(Path.GetTempPath(), folder);
        Assert.False(Path.Exists(folder));
        Assert.Equal(folder, child.StandardOutput.Trim());
        Assert.Equal($"{folder}/tdkd/broker.sock", BrokerAddress.ForUser(UserEnvironment.Current).Location);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("run")]
    [InlineData("/run/user/1000")]
    [InlineData("/run/user/1000/sample")]
    [InlineData("/var/run/user/1000")]
    public async Task A_program_that_could_reach_the_session_is_not_started(string? folder)
    {
        var environment = new Dictionary<string, string?> { [Variable] = folder };

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => ProcessRunner.RunAsync("/bin/true", [], new ProcessOptions { Environment = environment }));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => NoControllingTerminal.RunAsync("/bin/true", [], new ProcessOptions { Environment = environment }));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => PtyHarness.RunAsync(new PtyCommand("/bin/true", []) { Environment = environment }));
    }
}
