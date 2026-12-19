using System.Globalization;
using System.Runtime.Versioning;
using Tdkd.Broker.Daemon;
using Tdkd.Broker.Hardening;
using Tdkd.Broker.Hardening.Windows;
using Tdkd.Broker.Terminal;
using Tdkd.Broker.Tests.Commands;
using Tdkd.Contracts;
using Tdkd.TestSupport;
using Tdkd.TestSupport.Pty;

namespace Tdkd.Broker.Tests.Hardening.Windows;

/// <summary>Starts real processes through the launcher. What other programs can do with them is tested on the published broker.</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsLauncherTests : IDisposable
{
    private const uint NoCrashReport = 0x2; // SEM_NOGPFAULTERRORBOX
    private const string GoOnFile = "go-on";
    private const string ReportFile = "report";

    private readonly TemporaryDirectory _directory = new();

    public WindowsLauncherTests() => Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only");

    private string Folder => _directory.Root;

    public void Dispose() => _directory.Dispose();

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_terminal_is_free_while_the_protected_process_goes_on(bool redirect)
    {
        var result = await PtyHarness.RunAsync(new PtyCommand(DotnetHost.FileName, ArgumentsFor(nameof(Go_to_the_background)))
        {
            Environment = new Dictionary<string, string?> { ["LOCALAPPDATA"] = Folder, ["DOTNET_gcServer"] = "1", ["SAMPLE_KEY"] = "sample" },
            RedirectStandardStreams = redirect,
            WorkingDirectory = Folder,
        });

        Assert.True(result.ExitCode == ExitCodes.Success, result.Screen + result.StandardOutput + result.StandardError);
        Assert.Contains("before the release", redirect ? result.StandardOutput : result.Screen);
        Assert.False(File.Exists(PathOf(ReportFile)), "The process did not wait, so this proves nothing");

        File.WriteAllText(PathOf(GoOnFile), "");
        var report = await ReadWhenCompleteAsync(PathOf(ReportFile));
        Assert.Equal(
            ["console: none", "streams: 0 0 0", $"folder: {Environment.SystemDirectory}", "variables: ", "crash reports: off"],
            report);
        Assert.DoesNotContain("after the release", result.StandardOutput + result.Screen);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(7)]
    [InlineData(-1073741510)] // a process that Ctrl-C ended
    public async Task The_exit_code_of_the_protected_process_is_passed_on(int exitCode)
    {
        File.WriteAllText(PathOf("exit-code"), exitCode.ToString(CultureInfo.InvariantCulture));

        var result = await RunAsync(nameof(End_with_an_exit_code), new Dictionary<string, string?> { ["LOCALAPPDATA"] = Folder });

        Assert.Equal(exitCode, result.ExitCode);
    }

    [Fact]
    public async Task The_arguments_arrive_as_they_were_typed()
    {
        // A filter that leaves nothing out.
        const string unusual = "name=a \"sample\" %PATH% \\";

        var result = await RunAsync(
            nameof(Write_down_the_last_argument), new Dictionary<string, string?> { ["LOCALAPPDATA"] = Folder }, "-trait-", unusual);

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Equal(unusual, File.ReadAllText(PathOf(ReportFile)));
    }

    [Theory]
    [InlineData("1")]
    [InlineData("sample")]
    public async Task A_process_that_only_claims_to_be_protected_refuses_to_run(string handle)
    {
        var result = await RunAsync(
            nameof(End_with_an_exit_code),
            new Dictionary<string, string?> { ["LOCALAPPDATA"] = Folder, [LaunchedProcess.ReadyVariable] = handle });

        Assert.Equal(ExitCodes.UnsafeEnvironment, result.ExitCode);
        Assert.Contains("is not protected against other programs", result.StandardError);
    }

    /// <summary>The launcher builds the environment of the broker from nothing, so the variable would not arrive.</summary>
    [Fact]
    public async Task Unlock_explains_that_no_variable_can_hold_a_key()
    {
        using var world = new CommandWorld();

        var (exitCode, screen) = await world.RunInTerminalAsync(redirect: false, [], "unlock", "--key-env", "SAMPLE_KEY");

        Assert.Equal(ExitCodes.InvalidUsage, exitCode);
        Assert.Contains("On Windows, keys come only from the vault", screen);
    }

    /// <summary>Not a test of its own: the test above runs it as a program.</summary>
    [Fact(Explicit = true)]
    public void Go_to_the_background()
    {
        StartLikeTheBroker();
        Console.WriteLine("before the release");
        TerminalRelease.Detach();
        Console.WriteLine("after the release");
        while (!File.Exists(PathInFolder(GoOnFile)))
        {
            Thread.Sleep(20);
        }

        File.WriteAllLines(
            PathInFolder(ReportFile + ".tmp"),
            [
                $"console: {(WindowsConsole.HasWindow ? "still there" : "none")}",
                $"streams: {StandardStream.Input.Handle} {StandardStream.Output.Handle} {StandardStream.Error.Handle}",
                $"folder: {Environment.CurrentDirectory}",
                $"variables: {string.Join(' ', WindowsEnvironment.UnexpectedNames(ProcessHardening.CurrentVariableNames(), []))}",
                $"crash reports: {((SystemCalls.GetErrorMode() & NoCrashReport) != 0 ? "off" : "on")}",
            ]);
        File.Move(PathInFolder(ReportFile + ".tmp"), PathInFolder(ReportFile));
        Environment.Exit(0);
    }

    /// <summary>Not a test of its own: the test above runs it as a program.</summary>
    [Fact(Explicit = true)]
    public void End_with_an_exit_code()
    {
        StartLikeTheBroker();
        Environment.Exit(int.Parse(File.ReadAllText(PathInFolder("exit-code")), CultureInfo.InvariantCulture));
    }

    /// <summary>Not a test of its own: the test above runs it as a program.</summary>
    [Fact(Explicit = true)]
    public void Write_down_the_last_argument()
    {
        StartLikeTheBroker();
        File.WriteAllText(PathInFolder(ReportFile), Environment.GetCommandLineArgs()[^1]);
        Environment.Exit(0);
    }

    private static void StartLikeTheBroker()
    {
        if (ProcessHardening.ApplyAtStartup(["sample"]) is { } exitCode)
        {
            Environment.Exit(exitCode);
        }
    }

    private static string[] ArgumentsFor(string method) =>
    [
        typeof(WindowsLauncherTests).Assembly.Location, "-explicit", "only", "-method", $"{typeof(WindowsLauncherTests)}.{method}",
    ];

    private static Task<ProcessResult> RunAsync(string method, Dictionary<string, string?> variables, params string[] more) =>
        ProcessRunner.RunAsync(
            DotnetHost.FileName, [.. ArgumentsFor(method), .. more], new ProcessOptions { Environment = variables });

    private static async Task<string[]> ReadWhenCompleteAsync(string file)
    {
        for (var attempt = 0; attempt < 600 && !File.Exists(file); attempt++)
        {
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }

        return await File.ReadAllLinesAsync(file, TestContext.Current.CancellationToken);
    }

    /// <summary>The launcher passes on only a few variables, and this is one of them.</summary>
    private static string PathInFolder(string name) => Path.Combine(Environment.GetEnvironmentVariable("LOCALAPPDATA")!, name);

    private string PathOf(string name) => Path.Combine(Folder, name);
}
