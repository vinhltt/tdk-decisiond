using System.Runtime.Versioning;
using System.Security.Cryptography;
using Tdkd.TestSupport;
using Tdkd.TestSupport.Pty;

namespace Tdkd.Broker.Tests.Terminal;

/// <summary>Runs the broker's prompt in a child process that has a real terminal, or none.</summary>
public sealed class UserTerminalTests : IDisposable
{
    private const string Prompt = "Secret: ";
    private const string ReadSecret = "read-secret";

    private static readonly string Helper = Path.Combine(AppContext.BaseDirectory, "Tdkd.TestSupport.dll");

    private readonly TemporaryDirectory _directory = new();

    public UserTerminalTests() => Assert.SkipUnless(PtyHarness.IsSupported, "No terminal harness on this system");

    public void Dispose() => _directory.Dispose();

    [Fact]
    public async Task A_typed_secret_arrives_and_is_never_shown()
    {
        var sentinel = SentinelKey.Create();

        var result = await RunHelperAsync([PtyStep.TypeFile(Prompt, sentinel.WriteTo(_directory))]);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains(DigestOf(sentinel.Bytes), result.Screen);
        Assert.False(sentinel.IsIn(result.Screen), "The terminal showed the secret");
    }

    [Fact]
    public async Task The_prompt_uses_the_terminal_when_standard_streams_are_redirected()
    {
        var sentinel = SentinelKey.Create();

        var result = await RunHelperAsync(
            [PtyStep.TypeFile(Prompt, sentinel.WriteTo(_directory))], redirectStandardStreams: true);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains(Prompt, result.Screen);
        Assert.Equal(DigestOf(sentinel.Bytes), result.StandardOutput.Trim());
        Assert.Empty(result.StandardError);
        Assert.False(sentinel.IsIn(result.Screen), "The terminal showed the secret");
    }

    [Fact]
    public async Task Without_a_terminal_the_prompt_is_refused()
    {
        var result = await NoControllingTerminal.RunAsync(DotnetHost.FileName, [Helper, ReadSecret]);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal("NoTerminalException", result.StandardOutput.Trim());
    }

    [Theory]
    [InlineData("\n", "")]
    [InlineData("a b\tc \n", "a b\tc ")]
    [InlineData("pässwörd\n", "pässwörd")]
    [InlineData("typo\u007f\u007fed\n", "tyed")]
    [InlineData("first\nsecond\nthird\n", "first")] // a pasted text of several lines
    public async Task The_secret_is_the_typed_line_without_its_end(string typed, string expected)
    {
        var result = await RunHelperAsync([PtyStep.TypeText(Prompt, typed)]);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains(DigestOf(System.Text.Encoding.UTF8.GetBytes(expected)), result.Screen);
    }

    [Theory]
    [InlineData("wrong\u0015right\n", "right")] // Ctrl-U
    [InlineData("aü\u007fb\n", "ab")] // a character of two bytes goes as a whole
    [InlineData("ab\u0004\u0004", "ab")] // Ctrl-D twice ends a line that is not empty
    [InlineData("a\u001ab\n", "ab")] // Ctrl-Z
    public async Task The_keys_of_a_unix_terminal_edit_the_secret(string typed, string expected)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The console of Windows has keys of its own");

        var result = await RunHelperAsync([PtyStep.TypeText(Prompt, typed)]);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains(DigestOf(System.Text.Encoding.UTF8.GetBytes(expected)), result.Screen);
    }

    [Theory]
    [InlineData(1023)]
    [InlineData(1024)] // from here on, the terminal of macOS keeps no line end
    [InlineData(4000)]
    public async Task A_long_secret_arrives_complete(int length)
    {
        var secret = string.Concat(Enumerable.Range(0, length).Select(number => (char)('a' + (number % 26))));

        var result = await RunHelperAsync([PtyStep.TypeText(Prompt, secret + "\n")]);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains(DigestOf(System.Text.Encoding.UTF8.GetBytes(secret)), result.Screen);
    }

    /// <summary>
    /// The console of Windows can miss a key that arrives while a read starts, and then sleeps although the key is there. On a
    /// busy machine that happens about once in three hundred prompts when Enter follows a text that was there before.
    /// </summary>
    [Fact]
    public async Task Enter_is_not_missed_while_the_prompt_starts_to_read()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "On other systems the prompt forgets what was typed before it");
        const int programs = 4;
        const int count = 250;
        var secret = SentinelKey.Create();

        var results = await Task.WhenAll(Enumerable.Range(0, programs).Select(_ => RunHelperAsync(
            ["read-secrets-typed-ahead", $"{count}"],
            [
                .. Enumerable.Range(1, count).SelectMany(number => new[]
                {
                    PtyStep.TypeText($"Type {number}.", secret.Value), PtyStep.TypeText($"Secret {number}: ", "\n"),
                }),
            ])));

        Assert.All(results, result =>
        {
            Assert.Equal(0, result.ExitCode);
            Assert.Equal(Enumerable.Repeat(DigestOf(secret.Bytes), count), LinesOf(result.StandardOutput));
        });
    }

    /// <summary>What wakes the prompt goes into the same queue as the keys, and may come between any two of them.</summary>
    [Fact]
    public async Task A_long_pasted_secret_is_complete_although_the_prompt_is_woken_all_the_time()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only the prompt of Windows has to be woken");
        const int count = 20;
        const int parts = 60;
        var secrets = Enumerable.Range(0, count)
            .Select(_ => Enumerable.Range(0, parts).Select(_ => RandomNumberGenerator.GetHexString(65)).ToList()).ToList();

        // Every part arrives on its own, so that the console can be woken in between.
        var result = await RunHelperAsync(
            ["read-secrets-while-woken", $"{count}"],
            [
                .. secrets.SelectMany((secret, index) => secret.Append("\n").Select(
                    (part, position) => PtyStep.TypeText(position == 0 ? $"Secret {index + 1}: " : "", part))),
            ]);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(
            secrets.Select(secret => DigestOf(System.Text.Encoding.UTF8.GetBytes(string.Concat(secret)))),
            LinesOf(result.StandardOutput));
        var timesWoken = int.Parse(result.StandardError, System.Globalization.CultureInfo.InvariantCulture);
        Assert.True(timesWoken > count * parts, $"The prompt was woken only {timesWoken} times");
    }

    [Theory]
    [InlineData(4001)]
    [InlineData(4500)] // more than the terminal of Linux keeps of a line
    [InlineData(9000)]
    public async Task A_secret_that_is_too_long_is_refused(int length)
    {
        var result = await RunHelperAsync([PtyStep.TypeText(Prompt, new string('a', length) + "\n")]);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("SecretTooLongException", result.Screen);
    }

    [Fact]
    public async Task Ending_the_input_cancels_the_prompt()
    {
        var result = await RunHelperAsync([PtyStep.TypeText(Prompt, "\u0004")]);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("OperationCanceledException", result.Screen);
    }

    [Theory]
    [InlineData("sample\n")]
    [InlineData("\u0004")]
    [InlineData("\u0003")] // Ctrl-C
    [InlineData("\u001c")] // Ctrl-\
    [InlineData("\u001asample\n")] // Ctrl-Z, which the prompt ignores
    [InlineData("first\nsecond\n")]
    public async Task The_terminal_is_as_before_however_the_prompt_ends(string typed)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The mode of a Windows console is compared in a test of its own");

        // The shell ignores the signals itself, so it can show the terminal settings after the helper is gone.
        var script = $"trap : INT QUIT; before=$(stty -g); '{DotnetHost.FileName}' '{Helper}' {ReadSecret}; "
            + "[ \"$before\" = \"$(stty -g)\" ] && echo same settings; stty -a";

        var result = await PtyHarness.RunAsync(new PtyCommand("/bin/sh", ["-c", script])
        {
            Steps = [PtyStep.TypeText(Prompt, typed)],
        });

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("same settings", result.Screen);
        Assert.Matches(@"\secho\s", result.Screen);
        Assert.DoesNotMatch(@"\s-echo\s", result.Screen);
    }

    [Theory]
    [InlineData(6)]
    [InlineData(9000)]
    public async Task What_follows_the_first_line_of_a_pasted_text_reaches_no_other_program(int length)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Needs a Unix shell");
        var script = $"'{DotnetHost.FileName}' '{Helper}' {ReadSecret}; printf 'Next: '; read -r next; echo \"next=[$next]\"";

        var result = await PtyHarness.RunAsync(new PtyCommand("/bin/sh", ["-c", script])
        {
            Steps =
            [
                PtyStep.TypeText(Prompt, new string('a', length) + "\nsecond\nthird"),
                PtyStep.TypeText("Next: ", "typed later\n"),
            ],
        });

        Assert.Contains("next=[typed later]", result.Screen);
    }

    [Theory]
    [InlineData("sample\n")]
    [InlineData("\u0004")]
    [InlineData("\u001a")] // Ctrl-Z
    [InlineData("\u0003")] // Ctrl-C
    public async Task The_mode_of_the_console_is_restored_however_the_prompt_ends(string typed)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Needs a Windows console");

        var result = await PtyHarness.RunAsync(new PtyCommand(DotnetHost.FileName, [Helper, "compare-console-mode"])
        {
            Steps = [PtyStep.TypeText(Prompt, typed)],
        });

        Assert.Contains("same mode", result.Screen);
    }

    [Fact]
    [SupportedOSPlatform("windows")]
    public async Task Without_any_console_the_prompt_is_refused()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Other systems know only one way to be without a terminal");

        var result = await NoControllingTerminal.RunWithoutConsoleAsync(DotnetHost.FileName, [Helper, ReadSecret]);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal("NoTerminalException", result.StandardOutput.Trim());
    }

    private static Task<PtyResult> RunHelperAsync(PtyStep[] steps, bool redirectStandardStreams = false) =>
        RunHelperAsync([ReadSecret], steps, redirectStandardStreams);

    private static Task<PtyResult> RunHelperAsync(string[] arguments, PtyStep[] steps, bool redirectStandardStreams = true) =>
        PtyHarness.RunAsync(new PtyCommand(DotnetHost.FileName, [Helper, .. arguments])
        {
            Steps = steps,
            RedirectStandardStreams = redirectStandardStreams,
        });

    private static string[] LinesOf(string output) => output.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);

    private static string DigestOf(byte[] secret) => $"sha256:{Convert.ToHexStringLower(SHA256.HashData(secret))}";
}
