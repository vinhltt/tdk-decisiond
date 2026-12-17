using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace WindowsSpike;

/// <summary>The console of the user, independent of the standard streams.</summary>
internal static unsafe class Terminal
{
    private const uint ProcessedInput = 1;
    private const uint LineInput = 2;
    private const uint EchoInput = 4;
    private const uint ShareAll = 3;
    private const uint OpenExisting = 3;

    private static nint Open(string name) =>
        Native.CreateFileW(name, Native.GenericRead | Native.GenericWrite, ShareAll, 0, OpenExisting, 0, 0);

    public static string Describe()
    {
        var input = Open("CONIN$");
        if (input == -1)
        {
            return $"CONIN$ does not open: {Native.Outcome(false)}";
        }

        var mode = Native.GetConsoleMode(input, out var value) != 0 ? $"mode 0x{value:X}" : Native.Outcome(false);
        _ = Native.CloseHandle(input);
        return $"CONIN$ opens, {mode}, console window {(Native.GetConsoleWindow() == 0 ? "absent" : "present")}";
    }

    /// <summary>Reads one line as UTF-8 into a pinned buffer. Nothing but the prompt appears on the screen.</summary>
    public static byte[] ReadSecret(string prompt, bool echo = false)
    {
        var input = Open("CONIN$");
        var output = Open("CONOUT$");
        if (input == -1 || output == -1)
        {
            throw new InvalidOperationException("There is no console");
        }

        Protection.Check(Native.GetConsoleMode(input, out var original));
        var buffer = GC.AllocateArray<char>(16 * 1024, pinned: true);
        try
        {
            Protection.Check(Native.SetConsoleMode(input, ProcessedInput | LineInput | (echo ? EchoInput : 0)));
            fixed (char* text = prompt)
            {
                Protection.Check(Native.WriteConsoleW(output, text, (uint)prompt.Length, out _, 0));
            }

            uint count;
            fixed (char* target = buffer)
            {
                Protection.Check(Native.ReadConsoleW(input, target, (uint)buffer.Length, out count, 0));
            }

            var line = buffer.AsSpan(0, (int)count).TrimEnd("\r\n");
            var bytes = GC.AllocateArray<byte>(Encoding.UTF8.GetByteCount(line), pinned: true);
            Encoding.UTF8.GetBytes(line, bytes);
            return bytes;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(buffer.AsSpan()));
            _ = Native.SetConsoleMode(input, original);
            _ = Native.CloseHandle(input);
            _ = Native.CloseHandle(output);
        }
    }

    public static int Prompt(Arguments arguments, Report report)
    {
        var secret = ReadSecret("Vault passphrase: ", arguments.Has("echo"));
        report.Add("prompt.length", secret.Length);
        report.Add("prompt.hash", Sentinel.HashOf(secret));
        return 0;
    }

    /// <summary>Shows which ways to start a program leave it without a console.</summary>
    public static int Matrix(Arguments arguments, Report report)
    {
        (string Name, uint Flags)[] ways =
        [
            ("inherited", 0),
            ("DETACHED_PROCESS", Native.DetachedProcess),
            ("CREATE_NO_WINDOW", Native.CreateNoWindow),
            ("CREATE_NEW_CONSOLE", Native.CreateNewConsole),
        ];
        foreach (var (name, flags) in ways)
        {
            report.Try($"console.{name}", () =>
            {
                var file = Path.Combine(Path.GetTempPath(), $"console-{Guid.NewGuid():N}.txt");
                var child = Spawner.Start(
                    $"\"{Environment.ProcessPath}\" console --out {file}", new SpawnOptions { Flags = flags });
                var code = Spawner.WaitForExit(child.Process, 15_000);
                var content = File.Exists(file) ? File.ReadAllText(file).Trim() : "no result";
                File.Delete(file);
                return $"exit {code}: {content}";
            });
        }

        return 0;
    }
}

/// <param name="ExitCode">Null when the program had to be left running.</param>
internal sealed record PtyRun(uint? ExitCode, string Screen, bool SawPrompt, long MillisecondsToExit);

/// <summary>Runs a program in a pseudo console, waits for a text, types an answer and records the screen.</summary>
internal static class Pty
{
    private const uint Size = (40u << 16) | 400u; // 40 rows, 400 columns, so that few lines wrap

    public static PtyRun Run(string commandLine, string? waitFor, byte[] input, int milliseconds)
    {
        var (inputRead, inputWrite) = Spawner.CreatePipe();
        var (outputRead, outputWrite) = Spawner.CreatePipe();
        var created = Native.CreatePseudoConsole(Size, inputRead, outputWrite, 0, out var console);
        if (created != 0)
        {
            throw new InvalidOperationException($"CreatePseudoConsole failed with 0x{created:X8}");
        }

        _ = Native.CloseHandle(inputRead);
        _ = Native.CloseHandle(outputWrite);

        var screen = new StringBuilder();
        var reader = new Thread(() =>
        {
            using var stream = new FileStream(new SafeFileHandle(outputRead, true), FileAccess.Read, 0);
            var buffer = new byte[4096];
            try
            {
                int count;
                while ((count = stream.Read(buffer)) > 0)
                {
                    lock (screen)
                    {
                        screen.Append(Encoding.UTF8.GetString(buffer, 0, count));
                    }
                }
            }
            catch (IOException)
            {
                // The console was closed.
            }
        });
        reader.Start();

        // Without null handles, the child would use the redirected streams of this process and not the pseudo console.
        var clock = Stopwatch.StartNew();
        var child = Spawner.Start(commandLine, new SpawnOptions { PseudoConsole = console, Standard = (0, 0, 0) });
        var sawPrompt = waitFor is null || Wait.Until(() => Text().Contains(waitFor, StringComparison.Ordinal), milliseconds);
        using (var writer = new FileStream(new SafeFileHandle(inputWrite, true), FileAccess.Write, 0))
        {
            if (sawPrompt && input.Length > 0)
            {
                writer.Write(input);
            }

            var code = Spawner.WaitForExit(child.Process, (uint)milliseconds);
            var ended = clock.ElapsedMilliseconds;
            Thread.Sleep(300);
            Native.ClosePseudoConsole(console);
            reader.Join(5000);
            return new PtyRun(code, Text(), sawPrompt, ended);
        }

        string Text()
        {
            lock (screen)
            {
                return screen.ToString();
            }
        }
    }

    /// <summary>Types the content of a file, or a line of a given length, into a program that asks for a secret.</summary>
    public static int Host(Arguments arguments, Report report)
    {
        var secret = arguments.Get("type-file") is { } file
            ? File.ReadAllBytes(file)
            : Encoding.ASCII.GetBytes(new string('k', arguments.Number("type-length", 0)));
        var run = Run(
            arguments.Rest(), arguments.Get("wait"), secret.Length == 0 ? [] : [.. secret, (byte)'\r'],
            arguments.Number("timeout", 20_000));
        report.Add("pty.saw-prompt", run.SawPrompt);
        report.Add("pty.exit", run.ExitCode?.ToString() ?? "still running");
        report.Add("pty.milliseconds-to-exit", run.MillisecondsToExit);
        report.Add("pty.typed-length", secret.Length);
        report.Add("pty.typed-hash", Sentinel.HashOf(secret));
        report.Add("pty.secret-on-screen", secret.Length > 0 && run.Screen.Contains(Encoding.ASCII.GetString(secret), StringComparison.Ordinal));
        var visible = run.Screen.Replace("\u001b", "<ESC>", StringComparison.Ordinal).ReplaceLineEndings("<NL>");
        report.Add("pty.screen", visible.Length > 1500 ? visible[..1500] + "..." : visible);
        return 0;
    }
}
