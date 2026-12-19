using System.Diagnostics;
using System.Text;

namespace Tdkd.TestSupport.Pty;

/// <summary>
/// Drives <c>script</c>, which gives its child a new terminal and copies its own standard input and output to it.
/// </summary>
internal static class ScriptRunner
{
    public static async Task<PtyResult> RunAsync(PtyCommand command, Func<string, string[]> argumentsFor)
    {
        using var directory = new TemporaryDirectory();
        var outputFile = directory.PathOf("stdout");
        var errorFile = directory.PathOf("stderr");
        var shellCommand = "exec " + string.Join(' ', new[] { command.FileName }.Concat(command.Arguments).Select(Quote));
        if (command.RedirectStandardStreams)
        {
            shellCommand += $" </dev/null >{Quote(outputFile)} 2>{Quote(errorFile)}";
        }

        var start = new ProcessStartInfo("script", argumentsFor(shellCommand))
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            WorkingDirectory = command.WorkingDirectory ?? "",
        };
        ProcessRunner.Apply(command.Environment, start, command.KeepsLoginSession);
        start.Environment["SHELL"] = "/bin/sh"; // util-linux runs the command with this shell

        using var process = Process.Start(start)!;
        using var timeout = new CancellationTokenSource(command.Timeout);
        var screen = new StringBuilder();
        var steps = new Queue<PtyStep>(command.Steps);
        try
        {
            await DriveAsync(process, screen, steps, timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            var waiting = steps.TryPeek(out var step) ? $"the text '{step.WaitFor}'" : "the program to end";
            throw new TimeoutException($"Waited {command.Timeout} for {waiting}. The terminal shows:\n{screen}");
        }

        return new PtyResult(process.ExitCode, screen.ToString(), ReadIfExists(outputFile), ReadIfExists(errorFile));
    }

    private static async Task DriveAsync(
        Process process, StringBuilder screen, Queue<PtyStep> steps, CancellationToken cancellationToken)
    {
        // The input stays open until the end, because closing it makes script send an end-of-file to the terminal.
        var input = process.StandardInput.BaseStream;
        var buffer = new char[4096];
        var searchFrom = 0;
        int count;
        while ((count = await process.StandardOutput.ReadAsync(buffer, cancellationToken)) > 0)
        {
            screen.Append(buffer, 0, count);
            while (steps.TryPeek(out var step))
            {
                var shown = screen.ToString();
                var found = shown.IndexOf(step.WaitFor, searchFrom, StringComparison.Ordinal);
                if (found < 0)
                {
                    break;
                }

                searchFrom = found + step.WaitFor.Length;
                await input.WriteAsync(step.ReadInput(shown[..searchFrom]), cancellationToken);
                await input.FlushAsync(cancellationToken);
                steps.Dequeue();
            }
        }
    }

    private static string Quote(string argument) => $"'{argument.Replace("'", "'\\''", StringComparison.Ordinal)}'";

    private static string ReadIfExists(string file) => File.Exists(file) ? File.ReadAllText(file) : "";
}
