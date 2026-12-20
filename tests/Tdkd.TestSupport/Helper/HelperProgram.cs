using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Text.Json;
using Tdkd.Broker.Terminal;
using Tdkd.TestSupport.Memory;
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
    public const string CompareConsoleMode = "compare-console-mode";
    public const string AskOpenly = "ask-openly";
    public const string ShowArguments = "show-arguments";
    public const string SendBearer = "send-bearer";
    public const string Listen = "listen";
    public const string ProbeDaemon = "probe-daemon";
    public const string ProbeProcess = "probe-process";
    public const string ProbeWithoutDebugRight = "probe-without-debug-right";
    public const string SendRequest = "send-request";
    public const string UseFiles = "use-files";

    /// <summary>The assembly of this program next to the running test, to be started with <see cref="DotnetHost"/>.</summary>
    public static string AssemblyFile { get; } = Path.Combine(AppContext.BaseDirectory, "Tdkd.TestSupport.dll");

    public static int Run(string[] args) => args switch
    {
        [WithoutTerminal, var fileName, .. var arguments] => SessionLauncher.Run(fileName, arguments),
        [WithoutConsole, var fileName, .. var arguments] when OperatingSystem.IsWindows() =>
            SessionLauncher.RunOnWindows(fileName, arguments, ConsoleKind.None),
        [ReadSecret] => RunReadSecret(),
        [CompareConsoleMode] when OperatingSystem.IsWindows() => RunCompareConsoleMode(),
        [AskOpenly] => RunAskOpenly(),
        [ShowArguments, .. var arguments] when OperatingSystem.IsWindows() => RunShowArguments(arguments),
        [SendBearer, var address, var tokenFile] => DefaultHttpClient.Send(address, tokenFile),
        [Listen, var socketPath, var recordFile] => RecordingListener.RunUntilInputEnds(socketPath, recordFile),
        [ProbeDaemon, var optionsFile] => DaemonProbeProgram.Run(optionsFile),
        [ProbeProcess, var process] when OperatingSystem.IsWindows() => RunProbe(process, ProcessProbe.Open),
        [ProbeWithoutDebugRight, var process] when OperatingSystem.IsWindows() =>
            RunProbe(process, ProcessProbe.OpenWithoutDebugRight),
        [SendRequest, var address, var method, var path, .. var headers] => RunSendRequest(address, method, path, headers),
        [UseFiles, var folder, .. var files] when OperatingSystem.IsWindows() => RunUseFiles(folder, files),
        _ => 2,
    };

    /// <summary>
    /// Tries to list a folder, and to read, write and take over each file in it. The files are opened by their names. Most
    /// commands of Windows list the folder first, so for them a closed folder hides whether the files are closed as well.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static int RunUseFiles(string folder, string[] files)
    {
        Try("list", folder, () => _ = Directory.GetFileSystemEntries(folder));
        foreach (var file in files)
        {
            Try("read", file, () =>
            {
                using var stream = Open(FileAccess.Read);
                if (stream.ReadByte() < 0)
                {
                    throw new InvalidDataException($"{file} is empty");
                }
            });
            Try("write", file, () => Open(FileAccess.Write).Dispose());
            Try("open to everybody", file, () =>
            {
                var security = new FileSecurity();
                security.SetSecurityDescriptorSddlForm("D:P(A;;FA;;;WD)", AccessControlSections.Access);
                new FileInfo(file).SetAccessControl(security);
            });

            FileStream Open(FileAccess access) => new(file, FileMode.Open, access, FileShare.ReadWrite | FileShare.Delete);
        }

        return 0;

        static void Try(string action, string path, Action use)
        {
            try
            {
                use();
                Console.WriteLine($"done: {action} {path}");
            }
            catch (UnauthorizedAccessException)
            {
                Console.WriteLine($"refused: {action} {path}");
            }
        }
    }

    /// <summary>Opens a process as the user who runs this, looks for the secret from standard input, and prints the result.</summary>
    [SupportedOSPlatform("windows")]
    private static int RunProbe(string process, Func<int, SentinelKey, ProcessAccess> open)
    {
        var secret = SentinelKey.FromText(Console.In.ReadToEnd().Trim());
        Console.WriteLine(JsonSerializer.Serialize(open(int.Parse(process, CultureInfo.InvariantCulture), secret)));
        return 0;
    }

    /// <summary>Sends one request to the address of a broker and prints the status, the headers and the body of the answer.</summary>
    /// <param name="headers">Names and values by turns.</param>
    private static int RunSendRequest(string address, string method, string path, string[] headers)
    {
        using var client = LocalAddress.CreateClient(address);
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        foreach (var header in headers.Chunk(2))
        {
            request.Headers.TryAddWithoutValidation(header[0], header[1]);
        }

        try
        {
            using var response = client.Send(request);
            Console.WriteLine((int)response.StatusCode);
            Console.WriteLine(response.Headers);
            Console.WriteLine(response.Content.ReadAsStringAsync().GetAwaiter().GetResult());
            return 0;
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or UnauthorizedAccessException)
        {
            Console.WriteLine(exception.GetBaseException().Message);
            return 1;
        }
    }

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
