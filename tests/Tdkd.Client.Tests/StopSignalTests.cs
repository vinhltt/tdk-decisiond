using System.Diagnostics;
using Tdkd.Contracts;
using Tdkd.TestSupport;
using Tdkd.TestSupport.Upstream;

namespace Tdkd.Client.Tests;

/// <summary>Runs the client as a process of its own, because a signal ends the whole process.</summary>
public sealed class StopSignalTests : IDisposable
{
    private readonly ClientHarness _client = new();
    private Process? _process;

    public void Dispose()
    {
        if (_process is { HasExited: false })
        {
            _process.Kill(entireProcessTree: true);
        }

        _process?.Dispose();
        _client.Dispose();
    }

    [Theory]
    [InlineData("INT", ExitCodes.Interrupted)]
    [InlineData("TERM", ExitCodes.Terminated)]
    public async Task A_signal_during_a_call_has_an_exit_code_of_its_own_and_warns_about_the_cost(string signal, int exitCode)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "A test cannot send a signal to one process on Windows");
        var isCalled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var endpoint = await FakeUpstream.StartAsync();
        endpoint.Respond = _ =>
        {
            isCalled.TrySetResult();
            return new FakeResponse(200, "{}") { Delay = TimeSpan.FromMinutes(5) };
        };
        _client.WriteConfig(
            $$"""{"local_endpoints":[{"name":"sample-local","origin":"{{endpoint.Origin}}","format":"systemone"}]}""");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var process = Start("is", "--question", "Sample?", "--provider", "sample-local");
        var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var error = process.StandardError.ReadToEndAsync(timeout.Token);

        await isCalled.Task.WaitAsync(timeout.Token);
        await ProcessRunner.RunAsync("kill", [$"-{signal}", $"{process.Id}"]);
        await process.WaitForExitAsync(timeout.Token);

        Assert.Equal((exitCode, ""), (process.ExitCode, await output));
        Assert.Contains("may still count towards the budget", await error);
    }

    [Fact]
    public async Task A_signal_ends_a_program_that_waits_for_the_rest_of_its_input()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "A test cannot send a signal to one process on Windows");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var process = Start("decide");

        // More than a pipe holds, so this only ends when the program reads its input.
        await process.StandardInput.WriteAsync(new string(' ', 1024 * 1024).AsMemory(), timeout.Token);
        await ProcessRunner.RunAsync("kill", ["-INT", $"{process.Id}"]);
        await process.WaitForExitAsync(timeout.Token);

        Assert.Equal(ExitCodes.Interrupted, process.ExitCode);
    }

    private Process Start(params string[] args)
    {
        var start = new ProcessStartInfo(DotnetHost.FileName, [Path.Combine(AppContext.BaseDirectory, "tdkd.dll"), .. args])
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = _client.WorkingDirectory,
        };
        start.Environment["HOME"] = _client.User.Home;
        start.Environment["XDG_RUNTIME_DIR"] = _client.PathOf("run");
        foreach (var name in start.Environment.Keys.Where(IsSetting).ToList())
        {
            start.Environment.Remove(name);
        }

        return _process = Process.Start(start)!;
    }

    /// <summary>The settings of the person who runs the tests. Without them, every folder is below the temporary home.</summary>
    private static bool IsSetting(string name) =>
        name.StartsWith("TDKD_", StringComparison.Ordinal)
        || (name.StartsWith("XDG_", StringComparison.Ordinal) && name != "XDG_RUNTIME_DIR");
}
