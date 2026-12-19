using System.Diagnostics;
using Tdkd.TestSupport;

namespace Tdkd.E2E.Tests.Support;

/// <summary>Runs programs as another user, which needs root in a container or sudo on a CI runner.</summary>
internal static class OtherUser
{
    private const string Nobody = "65534";

    /// <summary>Returns the words to put in front of a command. Skips the test on a machine where this is not possible.</summary>
    public static async Task<string[]> RequireAsync()
    {
        if (Environment.IsPrivilegedProcess)
        {
            return [Requirements.Program("setpriv"), "--reuid", Nobody, "--regid", Nobody, "--clear-groups"];
        }

        var name = Environment.GetEnvironmentVariable("TDKD_STANDARD_USER");
        Requirements.Need(
            !string.IsNullOrEmpty(name) && (await ProcessRunner.RunAsync("sudo", ["-n", "true"])).ExitCode == 0,
            "Needs root, or sudo without a password and the name of another user in TDKD_STANDARD_USER");
        return ["sudo", "-n", "-u", name!];
    }
}

/// <summary>A <see cref="Tdkd.TestSupport.Sockets.RecordingListener"/> in a process of its own.</summary>
internal sealed class ListenerProcess : IDisposable
{
    private readonly Process _process;
    private readonly string _recordFile;

    private ListenerProcess(Process process, string recordFile)
    {
        _process = process;
        _recordFile = recordFile;
    }

    /// <param name="prefix">Words from <see cref="OtherUser.RequireAsync"/>, or none to run as the own user.</param>
    public static async Task<ListenerProcess> StartAsync(string[] prefix, string socketPath, string recordFile)
    {
        string[] command =
        [
            .. prefix, DotnetHost.FileName, Path.Combine(AppContext.BaseDirectory, "Tdkd.TestSupport.dll"), "listen", socketPath,
            recordFile,
        ];
        var process = Process.Start(new ProcessStartInfo(command[0], command[1..])
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
        })!;
        Assert.Equal("listening", await process.StandardOutput.ReadLineAsync(TestContext.Current.CancellationToken));
        return new ListenerProcess(process, recordFile);
    }

    /// <returns>The number of connections, and everything that was sent over them.</returns>
    public async Task<(int Connections, string Received)> StopAsync()
    {
        _process.StandardInput.Close();
        await _process.WaitForExitAsync(TestContext.Current.CancellationToken);
        Assert.Equal(0, _process.ExitCode);
        var lines = File.ReadAllText(_recordFile).Split('\n', 2);
        return (int.Parse(lines[0]["connections=".Length..]), lines[1]);
    }

    public void Dispose()
    {
        // Writes its last file once its input ends, so the folder can be deleted only after it is gone.
        _process.StandardInput.Close();
        _process.WaitForExit(TimeSpan.FromSeconds(10));
        _process.Dispose();
    }
}
