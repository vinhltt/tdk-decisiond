using Tdkd.TestSupport;
using Tdkd.TestSupport.Pty;

namespace Tdkd.Broker.Tests.TestSupport;

/// <summary>The terminal tests prove something only if the harness itself behaves; these tests check that on Windows.</summary>
public sealed class WindowsPtyTests
{
    private static readonly string Helper = Path.Combine(AppContext.BaseDirectory, "Tdkd.TestSupport.dll");

    public WindowsPtyTests() => Assert.SkipUnless(OperatingSystem.IsWindows(), "Needs a Windows console");

    [Fact]
    public async Task A_program_that_does_not_hide_its_input_is_caught()
    {
        using var directory = new TemporaryDirectory();
        var sentinel = SentinelKey.Create();

        var result = await PtyHarness.RunAsync(new PtyCommand(DotnetHost.FileName, [Helper, "ask-openly"])
        {
            Steps = [PtyStep.TypeFile("Secret: ", sentinel.WriteTo(directory))],
        });

        Assert.Contains("done", result.Screen);
        Assert.True(sentinel.IsIn(result.Screen), "The harness hid an echoed secret");
    }

    [Fact]
    public async Task Exit_code_arguments_and_streams_are_passed_through()
    {
        string[] arguments = ["it's a \"sample\" %PATH%", "", @"C:\sample folder\", @"\\""sample""\"];

        var result = await PtyHarness.RunAsync(
            new PtyCommand(DotnetHost.FileName, [Helper, "show-arguments", .. arguments]) { RedirectStandardStreams = true });

        Assert.Equal(7, result.ExitCode);
        Assert.Equal(string.Join('\n', arguments), result.StandardOutput);
        Assert.Equal("error", result.StandardError);
        Assert.Equal("screen", result.Screen.Trim());
    }

    [Fact]
    public async Task A_prompt_that_never_appears_is_a_timeout()
    {
        var command = new PtyCommand(DotnetHost.FileName, [Helper, "ask-openly"])
        {
            Steps = [PtyStep.TypeText("Another prompt: ", "\n")],
            Timeout = TimeSpan.FromSeconds(3),
        };

        var exception = await Assert.ThrowsAsync<TimeoutException>(() => PtyHarness.RunAsync(command));
        Assert.Contains("Another prompt: ", exception.Message);
        Assert.Contains("Secret: ", exception.Message);
    }

    [Fact]
    public async Task A_program_that_does_not_end_is_described_without_what_was_typed()
    {
        // Without Enter, the prompt goes on waiting.
        var command = new PtyCommand(DotnetHost.FileName, [Helper, "read-secret"])
        {
            Steps = [PtyStep.TypeText("Secret: ", "sample-text")],
            Timeout = TimeSpan.FromSeconds(3),
            RedirectStandardStreams = true,
        };

        var exception = await Assert.ThrowsAsync<TimeoutException>(() => PtyHarness.RunAsync(command));

        Assert.Contains("for the program to end", exception.Message);
        Assert.Contains("Typed 11 bytes at 'Secret: '", exception.Message);
        Assert.Matches(@"Running dotnet \d+: threads .*waiting \(\w+\)", exception.Message);
        Assert.Contains("the cursor is behind a text", exception.Message);
        Assert.DoesNotContain("sample-text", exception.Message);
    }

    [Fact]
    public async Task A_program_without_a_terminal_still_has_its_streams()
    {
        var result = await NoControllingTerminal.RunAsync(
            DotnetHost.FileName, [Helper, "ask-openly"], new ProcessOptions { StandardInput = "sample\n" });

        Assert.Equal((0, "Secret: done"), (result.ExitCode, result.StandardOutput.Trim()));
    }
}
