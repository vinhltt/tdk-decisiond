using System.Runtime.Versioning;
using Tdkd.Contracts;
using Tdkd.E2E.Tests.Support;
using Tdkd.TestSupport;
using Tdkd.TestSupport.Pty;

namespace Tdkd.E2E.Tests.Windows;

/// <summary>The program that the user starts only starts the protected one, and has to look as if it were that one.</summary>
[SupportedOSPlatform("windows")]
public sealed class StartTests
{
    public StartTests() => Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only");

    [Fact]
    public async Task Output_and_exit_code_come_from_the_protected_process()
    {
        var version = await ProcessRunner.RunAsync(PublishedBinaries.Broker, ["--version"]);
        var wrong = await ProcessRunner.RunAsync(PublishedBinaries.Broker, ["sample"]);

        Assert.Equal((ExitCodes.Success, ""), (version.ExitCode, version.StandardError));
        Assert.NotEmpty(version.StandardOutput.Trim());
        Assert.Equal((ExitCodes.InvalidUsage, ""), (wrong.ExitCode, wrong.StandardOutput));
        Assert.StartsWith("tdkd-broker: ", wrong.StandardError);
    }

    /// <summary>The variable tells the protected process where to report. It must not talk a process into being protected.</summary>
    [Theory]
    [InlineData("1")]
    [InlineData("sample")]
    public async Task Claiming_to_be_protected_is_not_enough(string handle)
    {
        await using var user = new BrokerSandbox(neverUnlocks: true);

        var result = await user.RunBrokerAsync(["setup"], [], new Dictionary<string, string?> { ["TDKD_LAUNCHER_HANDLE"] = handle });

        Assert.Equal(ExitCodes.UnsafeEnvironment, result.ExitCode);
        Assert.Contains("is not protected against other programs", result.StandardError);
        Assert.False(File.Exists(user.VaultFile));
    }

    /// <summary>The shells of agents have a console that nobody sees, or none. Neither may be asked for a secret.</summary>
    [Fact]
    public async Task Without_a_console_the_broker_asks_nobody()
    {
        await using var user = new BrokerSandbox(neverUnlocks: true);

        var result = await NoControllingTerminal.RunWithoutConsoleAsync(
            user.Broker, ["setup"], new ProcessOptions { Environment = user.Environment, StandardInput = "\n\n\n\n" });

        Assert.Equal(ExitCodes.NoTerminal, result.ExitCode);
        Assert.Contains("needs your terminal", result.StandardError);
        Assert.False(File.Exists(user.VaultFile));
    }
}
