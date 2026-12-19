using System.Diagnostics;

namespace Tdkd.E2E.Tests;

public class RuntimeDiagnosticsTests
{
    // Makes a .NET runtime with diagnostics wait at startup, with its socket open, until a debugger connects.
    private const string WaitForDebugger = "DOTNET_DefaultDiagnosticPortSuspend";

    [Theory]
    [InlineData("tdkd")]
    [InlineData("tdkd-broker")]
    public async Task No_diagnostics_socket_is_open_while_a_program_runs(string program)
    {
        var start = new ProcessStartInfo(program == "tdkd" ? PublishedBinaries.Client : PublishedBinaries.Broker, ["--version"])
        {
            RedirectStandardOutput = true,
            Environment = { [WaitForDebugger] = "1" },
        };
        using var process = Process.Start(start)!;
        var sockets = new List<string>();
        var deadline = Stopwatch.StartNew();
        while (!process.HasExited && sockets.Count == 0 && deadline.Elapsed < TimeSpan.FromSeconds(10))
        {
            sockets.AddRange(OperatingSystem.IsWindows()
                ? FindPipes(program)
                : Directory.EnumerateFileSystemEntries(Path.GetTempPath(), $"dotnet-diagnostic-{process.Id}-*"));
            await Task.Delay(1, TestContext.Current.CancellationToken);
        }

        var ended = process.HasExited;
        if (!ended)
        {
            process.Kill();
        }

        Assert.Empty(sockets);
        Assert.True(ended, $"{program} waited for a debugger, so its runtime has a diagnostics port");
        Assert.Equal(0, process.ExitCode);
    }

    /// <summary>Windows has a pipe instead. Every process of the program counts, because the broker starts a second one.</summary>
    private static IEnumerable<string> FindPipes(string program)
    {
        var names = Process.GetProcessesByName(program).Select(process => $"dotnet-diagnostic-{process.Id}").ToHashSet();
        return Directory.EnumerateFileSystemEntries(@"\\.\pipe\").Where(pipe => names.Contains(Path.GetFileName(pipe)));
    }
}
