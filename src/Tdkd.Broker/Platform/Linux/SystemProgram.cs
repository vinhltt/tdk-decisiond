using System.Diagnostics;
using Tdkd.Broker.Commands;
using Tdkd.Contracts;
using Tdkd.Vault;

namespace Tdkd.Broker.Platform.Linux;

/// <param name="Output">What the program printed, in a pinned buffer. Whoever asked for a secret zeroes it.</param>
/// <param name="Error">Its messages as one line.</param>
internal sealed record SystemProgramResult(int ExitCode, byte[] Output, string Error)
{
    public bool Succeeded => ExitCode == 0;
}

/// <summary>
/// Runs a program of the system by its absolute path and with an environment made here, so that nothing the caller of a
/// privileged command has set decides which program runs or how.
/// </summary>
internal static class SystemProgram
{
    private const int MaxOutputBytes = 64 * 1024;

    private static readonly string[] Folders = ["/usr/bin", "/usr/sbin", "/bin", "/sbin"];

    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);

    /// <summary>Returns null when the system does not have the program.</summary>
    public static string? Find(string name) =>
        Folders.Select(folder => Path.Combine(folder, name)).FirstOrDefault(File.Exists);

    /// <exception cref="CommandException">The program is missing or failed.</exception>
    public static void Require(string name, params string[] arguments)
    {
        var result = Run(name, arguments);
        if (!result.Succeeded)
        {
            throw Failed(name, arguments, result);
        }
    }

    /// <param name="input">Written to the program's standard input.</param>
    /// <exception cref="CommandException">The program is missing, or did not end in time.</exception>
    public static SystemProgramResult Run(
        string name, IReadOnlyList<string> arguments, ReadOnlySpan<byte> input = default, TimeSpan? timeout = null)
    {
        var start = new ProcessStartInfo(
            Find(name) ?? throw new CommandException($"This system has no program '{name}', which the service needs."), arguments)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = "/",
        };
        start.Environment.Clear();
        start.Environment["PATH"] = string.Join(':', Folders);
        start.Environment["LC_ALL"] = "C";

        using var process = Process.Start(start)!;
        using var limit = new CancellationTokenSource(timeout ?? DefaultTimeout);
        using var stop = limit.Token.Register(() => process.Kill(entireProcessTree: true));
        var error = process.StandardError.ReadToEndAsync(CancellationToken.None);
        WriteInput(process, input);
        var output = ReadOutput(process);
        process.WaitForExit();
        if (limit.IsCancellationRequested)
        {
            SecretBytes.Zero(output);
            throw new CommandException($"'{name}' did not end in time and was stopped.", ExitCodes.InternalError);
        }

        return new SystemProgramResult(process.ExitCode, output, OneLine(error.Result));
    }

    public static CommandException Failed(string name, IReadOnlyList<string> arguments, SystemProgramResult result) => new(
        $"'{name} {string.Join(' ', arguments)}' failed with exit code {result.ExitCode}"
        + (result.Error.Length == 0 ? "." : $": {result.Error}"),
        ExitCodes.InternalError);

    private static void WriteInput(Process process, ReadOnlySpan<byte> input)
    {
        try
        {
            // Past the text writer, which would keep a copy in a buffer of its own.
            process.StandardInput.BaseStream.Write(input);
            process.StandardInput.Close();
        }
        catch (IOException)
        {
            // The program ended without reading its input. Its exit code says why.
        }
    }

    private static byte[] ReadOutput(Process process)
    {
        var buffer = SecretBytes.Allocate(MaxOutputBytes);
        try
        {
            var length = 0;
            int count;
            while ((count = process.StandardOutput.BaseStream.Read(buffer.AsSpan(length))) > 0)
            {
                length += count;
            }

            return SecretBytes.Copy(buffer.AsSpan(0, length));
        }
        finally
        {
            SecretBytes.Zero(buffer);
        }
    }

    private static string OneLine(string text) => string.Join(
        ' ', text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
}
