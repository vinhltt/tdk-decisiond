using Tdkd.TestSupport;
using Tdkd.TestSupport.Pty;

namespace Tdkd.Broker.Tests.TestSupport;

/// <summary>The terminal tests prove something only if the harness itself behaves; these tests check that.</summary>
public sealed class PtyHarnessTests
{
    // Opening /dev/tty is what decides whether a process has a controlling terminal.
    private const string OpenTerminal = "if (: </dev/tty) 2>/dev/null; then echo terminal; else echo none; fi";

    public PtyHarnessTests() => Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows has no shell to run these commands");

    [Fact]
    public async Task The_harness_gives_a_controlling_terminal()
    {
        var result = await PtyHarness.RunAsync(Shell(OpenTerminal) with { RedirectStandardStreams = true });

        Assert.Equal("terminal", result.StandardOutput.Trim());
    }

    [Fact]
    public async Task The_launcher_takes_the_controlling_terminal_away()
    {
        // Started inside the harness, so that there is a terminal to lose even on a build server. The shell shows first that
        // the terminal is there, and it stays the parent, because a session leader cannot start another session.
        var helper = Path.Combine(AppContext.BaseDirectory, "Tdkd.TestSupport.dll");
        var command = Shell($"{OpenTerminal}; '{DotnetHost.FileName}' '{helper}' without-terminal /bin/sh -c '{OpenTerminal}'; exit $?");

        var result = await PtyHarness.RunAsync(command with { RedirectStandardStreams = true });

        Assert.Equal("terminal\nnone\n", result.StandardOutput);
        Assert.Equal("none", (await NoControllingTerminal.RunAsync("/bin/sh", ["-c", OpenTerminal])).StandardOutput.Trim());
    }

    [Fact]
    public async Task A_program_that_does_not_hide_its_input_is_caught()
    {
        using var directory = new TemporaryDirectory();
        var sentinel = SentinelKey.Create();

        var result = await PtyHarness.RunAsync(Shell("printf 'Secret: '; read line; echo done") with
        {
            Steps = [PtyStep.TypeFile("Secret: ", sentinel.WriteTo(directory))],
        });

        Assert.Contains("done", result.Screen);
        Assert.True(sentinel.IsIn(result.Screen), "The harness hid an echoed secret");
    }

    [Fact]
    public async Task Exit_code_arguments_and_streams_are_passed_through()
    {
        var result = await PtyHarness.RunAsync(
            new PtyCommand("/bin/sh", ["-c", "echo \"$0\"; echo err >&2; echo tty >/dev/tty; exit 7", "it's a \"sample\" $HOME"])
            {
                RedirectStandardStreams = true,
            });

        Assert.Equal(7, result.ExitCode);
        Assert.Equal("it's a \"sample\" $HOME\n", result.StandardOutput);
        Assert.Equal("err\n", result.StandardError);
        Assert.Equal("tty", result.Screen.Trim());
    }

    [Fact]
    public async Task The_launcher_passes_through_exit_code_and_input()
    {
        var result = await NoControllingTerminal.RunAsync(
            "/bin/sh", ["-c", "cat; exit 7"], new ProcessOptions { StandardInput = "sample" });

        Assert.Equal(7, result.ExitCode);
        Assert.Equal("sample", result.StandardOutput);
    }

    [Fact]
    public async Task A_prompt_that_never_appears_is_a_timeout()
    {
        var command = Shell("sleep 30") with
        {
            Steps = [PtyStep.TypeText("Secret: ", "\n")],
            Timeout = TimeSpan.FromMilliseconds(500),
        };

        var exception = await Assert.ThrowsAsync<TimeoutException>(() => PtyHarness.RunAsync(command));
        Assert.Contains("Secret: ", exception.Message);
    }

    private static PtyCommand Shell(string script) => new("/bin/sh", ["-c", script]);
}
