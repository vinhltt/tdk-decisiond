using System.ComponentModel;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using Tdkd.TestSupport.Helper;
using Tdkd.TestSupport.Windows;

namespace Tdkd.TestSupport.Pty;

/// <summary>
/// Describes a program that should have ended. That is rare and happens on build servers, so one timeout has to say whether the
/// program still waits for a key, does something else, or has ended without anybody noticing.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class HangReport
{
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(15);

    /// <param name="typed">What was typed, without its content.</param>
    public static async Task<string> CreateAsync(WindowsProcess program, nint console, IEnumerable<string> typed)
    {
        var report = new StringBuilder();
        foreach (var step in typed)
        {
            report.AppendLine($"Typed {step}");
        }

        // The processes come first, because the probe that looks at the console is one more program that uses it.
        foreach (var process in ProcessTable.FamilyOf(program.ProcessId))
        {
            report.AppendLine($"Running {ProcessTable.Describe(process)}");
        }

        try
        {
            var state = await ProbeAsync(console);
            report.AppendLine(
                $"Console with mode 0x{state.KeyboardMode:x}: {state.WaitingKeys} events of keys and {state.OtherEvents} others wait, "
                + $"the cursor is {(state.IsCursorAtLineStart ? "at the start of a line" : "behind a text")}");
        }
        catch (Exception exception) when (exception is TimeoutException or IOException or Win32Exception or JsonException)
        {
            report.AppendLine($"The console could not be asked: {exception.Message}");
        }

        return report.ToString();
    }

    /// <summary>Runs <see cref="ConsoleState"/> in a process of its own, because a process has only one console.</summary>
    private static async Task<ConsoleState> ProbeAsync(nint console)
    {
        using var directory = new TemporaryDirectory();
        var file = directory.PathOf("console");
        using var timeout = new CancellationTokenSource(ProbeTimeout);
        using (var output = File.OpenHandle(file, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
        {
            var streams = new StandardHandles(0, output.DangerousGetHandle(), output.DangerousGetHandle());
            using var probe = WindowsProcess.Start(
                DotnetHost.FileName, [HelperProgram.AssemblyFile, HelperProgram.DescribeConsole], streams, ConsoleKind.Shared, console);
            try
            {
                await probe.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                probe.Kill();
                throw new TimeoutException($"no answer within {ProbeTimeout}");
            }

            if (probe.ExitCode != 0)
            {
                throw new TimeoutException("it did not answer the program that asked");
            }
        }

        return JsonSerializer.Deserialize<ConsoleState>(SharedFile.ReadAllText(file)) ?? throw new JsonException("no answer");
    }
}
