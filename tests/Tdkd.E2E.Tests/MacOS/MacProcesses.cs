using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Tdkd.E2E.Tests.MacOS;

/// <summary>What another process of the same user can find out about a process on macOS.</summary>
[SupportedOSPlatform("macos")]
internal static class MacProcesses
{
    private const int Kernel = 1; // CTL_KERN
    private const int ArgumentsAndEnvironment = 49; // KERN_PROCARGS2
    private const int MaxArgumentsSize = 1024 * 1024; // ARG_MAX

    /// <summary>True until the process ended, also when its parent has not collected it yet.</summary>
    public static bool IsRunning(int process) => Field(process, "state") is { } state && !state.StartsWith('Z');

    /// <param name="keyword">One of those that the manual of <c>ps</c> lists.</param>
    /// <returns>Null when there is no such process.</returns>
    public static string? Field(int process, string keyword) =>
        Run("/bin/ps", "-ww", "-o", $"{keyword}=", "-p", $"{process}").Trim() is { Length: > 0 } value ? value : null;

    /// <summary>The processes whose command line has these words, in order of their ids.</summary>
    public static IReadOnlyList<int> FindByArgument(string program, string argument) =>
    [
        .. Run("/bin/ps", "-axww", "-o", "pid=,command=").Split('\n')
            .Select(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Where(words => words.Length > 1 && words[1] == program && words.Contains(argument))
            .Select(words => int.Parse(words[0], CultureInfo.InvariantCulture))
            .Order(),
    ];

    /// <summary>Where the process runs, and what its three standard streams lead to.</summary>
    public static (string? Directory, IReadOnlyList<string?> Streams) OpenFiles(int process)
    {
        // One line for each field: "f" and the descriptor, then "n" and the name.
        var lines = Run("/usr/sbin/lsof", "-a", "-p", $"{process}", "-d", "cwd,0-2", "-Ffn").Split('\n');
        return (NameOf("cwd"), [NameOf("0"), NameOf("1"), NameOf("2")]);

        string? NameOf(string descriptor) => Array.IndexOf(lines, $"f{descriptor}") is >= 0 and var line
            ? lines[line + 1][1..]
            : null;
    }

    /// <summary>Returns the command line and the environment as the kernel shows them, or null when it refuses.</summary>
    public static byte[]? ReadArgumentsAndEnvironment(int process)
    {
        var buffer = new byte[MaxArgumentsSize];
        var size = (nuint)buffer.Length;
        return sysctl([Kernel, ArgumentsAndEnvironment, process], 3, buffer, ref size, 0, 0) == 0
            ? buffer[..(int)size]
            : null;
    }

    private static string Run(string program, params string[] arguments)
    {
        using var process = Process.Start(
            new ProcessStartInfo(program, arguments) { RedirectStandardOutput = true, RedirectStandardError = true })!;
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        _ = error.Result; // lsof warns about things that have nothing to do with the process
        process.WaitForExit();
        return output;
    }

    [DllImport("libc")]
    private static extern int sysctl(
        int[] name, uint nameLength, [Out] byte[] old, ref nuint oldSize, nint value, nuint valueSize);
}
