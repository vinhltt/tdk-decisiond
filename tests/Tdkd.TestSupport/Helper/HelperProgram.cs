using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using Tdkd.Broker.Terminal;
using Tdkd.TestSupport.Memory;
using Tdkd.TestSupport.Pty;
using Tdkd.TestSupport.Sockets;
using Tdkd.TestSupport.Upstream;
using Tdkd.TestSupport.Windows;

namespace Tdkd.TestSupport.Helper;

/// <summary>The program that tests start as a child process.</summary>
internal static class HelperProgram
{
    public const string WithoutTerminal = "without-terminal";
    public const string WithoutConsole = "without-console";
    public const string ReadSecret = "read-secret";
    public const string ReadSecretsTypedAhead = "read-secrets-typed-ahead";
    public const string CompareConsoleMode = "compare-console-mode";
    public const string AskOpenly = "ask-openly";
    public const string ShowArguments = "show-arguments";
    public const string SendBearer = "send-bearer";
    public const string Listen = "listen";
    public const string ProbeDaemon = "probe-daemon";
    public const string DescribeConsole = "describe-console";

    /// <summary>The assembly of this program next to the running test, to be started with <see cref="DotnetHost"/>.</summary>
    public static string AssemblyFile { get; } = Path.Combine(AppContext.BaseDirectory, "Tdkd.TestSupport.dll");

    public static int Run(string[] args) => args switch
    {
        [WithoutTerminal, var fileName, .. var arguments] => SessionLauncher.Run(fileName, arguments),
        [WithoutConsole, var fileName, .. var arguments] when OperatingSystem.IsWindows() =>
            SessionLauncher.RunOnWindows(fileName, arguments, ConsoleKind.None),
        [ReadSecret] => RunReadSecret(),
        [ReadSecretsTypedAhead, var count] => RunReadSecretsTypedAhead(int.Parse(count, CultureInfo.InvariantCulture)),
        [CompareConsoleMode] when OperatingSystem.IsWindows() => RunCompareConsoleMode(),
        [AskOpenly] => RunAskOpenly(),
        [ShowArguments, .. var arguments] when OperatingSystem.IsWindows() => RunShowArguments(arguments),
        [SendBearer, var address, var tokenFile] => DefaultHttpClient.Send(address, tokenFile),
        [Listen, var socketPath, var recordFile] => RecordingListener.RunUntilInputEnds(socketPath, recordFile),
        [ProbeDaemon, var optionsFile] => DaemonProbeProgram.Run(optionsFile),
        [DescribeConsole] when OperatingSystem.IsWindows() => ConsoleState.Print(),
        _ => 2,
    };

    /// <summary>Reads a secret with the broker's prompt and prints only its SHA-256, so a test can check what arrived.</summary>
    private static int RunReadSecret()
    {
        try
        {
            using var terminal = UserTerminal.Open();
            Console.WriteLine($"sha256:{Convert.ToHexStringLower(SHA256.HashData(terminal.ReadSecret("Secret: ")))}");
            return 0;
        }
        catch (Exception exception) when (
            exception is NoTerminalException or OperationCanceledException or SecretTooLongException)
        {
            Console.WriteLine(exception.GetType().Name);
            return 1;
        }
    }

    /// <summary>
    /// Reads secrets whose text is typed before the prompt, so that only Enter arrives while the prompt starts to read. Prints the
    /// SHA-256 of each.
    /// </summary>
    private static int RunReadSecretsTypedAhead(int count)
    {
        using var terminal = UserTerminal.Open();
        for (var number = 1; number <= count; number++)
        {
            terminal.WriteLine($"Type {number}.");
            Thread.Sleep(20);
            Console.WriteLine($"sha256:{Convert.ToHexStringLower(SHA256.HashData(terminal.ReadSecret($"Secret {number}: ")))}");
        }

        return 0;
    }

    /// <summary>
    /// Runs <see cref="ReadSecret"/> in another process and shows whether the console is as before. The mode of a console
    /// outlives the program that set it, also when Ctrl-C ended that program.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static int RunCompareConsoleMode()
    {
        using var keepRunning = PosixSignalRegistration.Create(PosixSignal.SIGINT, context => context.Cancel = true);
        using var keyboard = WindowsConsole.Open(WindowsConsole.Input);
        var before = WindowsConsole.GetMode(keyboard);
        using (var reader = Process.Start(new ProcessStartInfo(DotnetHost.FileName, [AssemblyFile, ReadSecret]))!)
        {
            reader.WaitForExit();
        }

        Console.WriteLine(WindowsConsole.GetMode(keyboard) == before ? "same mode" : "another mode");
        return 0;
    }

    /// <summary>Asks for a secret the wrong way: the terminal shows what is typed.</summary>
    private static int RunAskOpenly()
    {
        Console.Write("Secret: ");
        _ = Console.ReadLine();
        Console.WriteLine("done");
        return 0;
    }

    /// <summary>Uses each way out of a program: both streams, the console and the exit code.</summary>
    [SupportedOSPlatform("windows")]
    private static int RunShowArguments(string[] arguments)
    {
        using var screen = WindowsConsole.Open(WindowsConsole.Output);
        WindowsConsole.Write(screen, "screen\r\n");
        Console.Out.Write(string.Join('\n', arguments));
        Console.Error.Write("error");
        return 7;
    }
}
