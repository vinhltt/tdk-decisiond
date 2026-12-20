using System.Diagnostics;

namespace Tdkd.TestSupport;

public sealed record ProcessResult(int ExitCode, string StandardOutput, string StandardError);

public sealed record ProcessOptions
{
    /// <summary>Added to this process's environment; a null value removes the variable.</summary>
    public IReadOnlyDictionary<string, string?> Environment { get; init; } = new Dictionary<string, string?>();

    public string? WorkingDirectory { get; init; }

    /// <summary>Text for standard input, which is a pipe that closes after it.</summary>
    public string StandardInput { get; init; } = "";

    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>For a program that needs the login session, such as podman. Never for one that runs the broker or the client.</summary>
    public bool KeepsLoginSession { get; init; }

    /// <summary>On Windows: runs the program as this user, whose folders the variables then have to name.</summary>
    public Windows.WindowsUser? User { get; init; }
}

/// <summary>Runs a program with piped standard streams and collects what it printed.</summary>
public static class ProcessRunner
{
    /// <exception cref="TimeoutException">The program did not end in time; it and its children were killed.</exception>
    public static async Task<ProcessResult> RunAsync(
        string fileName, IEnumerable<string> arguments, ProcessOptions? options = null)
    {
        options ??= new ProcessOptions();
        using var process = Start(fileName, arguments, options);
        using var timeout = new CancellationTokenSource(options.Timeout);
        try
        {
            // On Windows the asynchronous methods of these streams block a thread of the pool until the program ends.
            var output = OwnThread.RunAsync(process.StandardOutput.ReadToEnd).WaitAsync(timeout.Token);
            var error = OwnThread.RunAsync(process.StandardError.ReadToEnd).WaitAsync(timeout.Token);
            await WriteInputAsync(process, options.StandardInput, timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            return new ProcessResult(process.ExitCode, await output, await error);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException($"{Path.GetFileName(fileName)} did not end within {options.Timeout}");
        }
    }

    /// <summary>Starts a program that a test talks to while it runs. The caller writes its input and waits for its end.</summary>
    public static Process Start(string fileName, IEnumerable<string> arguments, ProcessOptions options)
    {
        var start = new ProcessStartInfo(fileName, arguments)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = options.WorkingDirectory ?? "",
        };
        Apply(options.Environment, start, options.KeepsLoginSession);
        if (OperatingSystem.IsWindows() && options.User is { } user)
        {
            (start.UserName, start.Domain, start.PasswordInClearText) = (user.Name, ".", user.Password);
            start.LoadUserProfile = true;
            start.CreateNoWindow = true;
        }

        return Process.Start(start)!;
    }

    internal static void Apply(IReadOnlyDictionary<string, string?> variables, ProcessStartInfo start, bool keepsLoginSession)
    {
        foreach (var (name, value) in variables)
        {
            start.Environment[name] = value;
        }

        LoginSession.Guard(start, keepsLoginSession);
    }

    private static async Task WriteInputAsync(Process process, string input, CancellationToken cancellationToken)
    {
        try
        {
            await process.StandardInput.WriteAsync(input.AsMemory(), cancellationToken);
            process.StandardInput.Close();
        }
        catch (IOException)
        {
            // The program ended without reading its input, which is a normal outcome for a refused command.
        }
    }
}
