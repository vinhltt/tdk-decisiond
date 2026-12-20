using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Tdkd.E2E.Tests.MacOS;
using Tdkd.TestSupport;

namespace Tdkd.E2E.Tests.KeySources;

/// <summary>What another process of the same user can find out about a process on Linux and macOS.</summary>
[UnsupportedOSPlatform("windows")]
internal static class ProcessProbe
{
    private const int SetChildSubreaper = 36; // PR_SET_CHILD_SUBREAPER
    private const int InterruptSignal = 2; // SIGINT
    private const int NoWait = 1; // WNOHANG
    private const int ChunkSize = 1024 * 1024;

    /// <summary>The processes whose command line contains an argument. The command line is always readable.</summary>
    public static IReadOnlyList<int> FindByArgument(string program, string argument) => OperatingSystem.IsMacOS()
        ? MacProcesses.FindByArgument(program, argument)
        :
    [
        .. Directory.EnumerateDirectories("/proc")
            .Select(directory => Path.GetFileName(directory))
            .Where(name => name.All(char.IsAsciiDigit))
            .Where(name => ReadText($"/proc/{name}/cmdline")?.Split('\0') is [var first, ..] arguments
                && first == program && arguments.Contains(argument))
            .Select(name => int.Parse(name, CultureInfo.InvariantCulture))
            .Order(),
    ];

    /// <summary>Waits until there are that many processes, and returns them.</summary>
    public static async Task<IReadOnlyList<int>> WaitForAsync(string program, string argument, int count)
    {
        IReadOnlyList<int> found = [];
        for (var attempt = 0; attempt < 500; attempt++)
        {
            found = FindByArgument(program, argument);
            if (found.Count == count)
            {
                break;
            }

            await Task.Delay(20);
        }

        Assert.Equal(count, found.Count);
        return found;
    }

    public static int ParentOf(int process) => int.Parse(
        OperatingSystem.IsMacOS() ? MacProcesses.Field(process, "ppid")! : StatusFields(process)![1], CultureInfo.InvariantCulture);

    public static int GroupOf(int process) => int.Parse(
        OperatingSystem.IsMacOS() ? MacProcesses.Field(process, "pgid")! : StatusFields(process)![2], CultureInfo.InvariantCulture);

    /// <summary>Returns the environment as the kernel shows it, or null when it refuses.</summary>
    public static byte[]? ReadEnvironment(int process)
    {
        if (OperatingSystem.IsMacOS())
        {
            return MacProcesses.ReadArgumentsAndEnvironment(process);
        }

        try
        {
            return File.ReadAllBytes($"/proc/{process}/environ");
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Counts the copies of a secret in everything the process can write to, as bytes and as the text of the runtime.
    /// </summary>
    public static async Task<(int Bytes, int Text)> CountInMemoryAsync(int process, SentinelKey secret)
    {
        if (OperatingSystem.IsMacOS())
        {
            using var reader = await MemoryReader.CreateAsync();
            var found = await reader.SearchAsync(process, secret);
            Assert.True(found.Refusal is null, $"The system refuses to show the memory: {found.Refusal}");
            return (found.Bytes, found.Text);
        }

        var bytes = secret.Bytes;
        var text = Encoding.Unicode.GetBytes(secret.Value);
        var counts = (Bytes: 0, Text: 0);
        using var memory = File.OpenHandle($"/proc/{process}/mem");
        foreach (var line in File.ReadAllLines($"/proc/{process}/maps"))
        {
            var fields = line.Split(' ');
            if (!fields[1].StartsWith("rw", StringComparison.Ordinal))
            {
                continue;
            }

            var range = fields[0].Split('-');
            var start = long.Parse(range[0], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            var end = long.Parse(range[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            counts.Bytes += Count(memory, start, end, bytes);
            counts.Text += Count(memory, start, end, text);
        }

        return counts;
    }

    /// <summary>True when the process has ended, also when its parent has not collected it yet.</summary>
    public static async Task<bool> HasEndedAsync(int process)
    {
        for (var attempt = 0; attempt < 500; attempt++)
        {
            if (OperatingSystem.IsMacOS()
                ? !MacProcesses.IsRunning(process)
                : StatusFields(process) is not { } fields || fields[0] == "Z")
            {
                return true;
            }

            await Task.Delay(20);
        }

        return false;
    }

    /// <summary>Does to a process group what Ctrl-C does to the one in the foreground of a terminal.</summary>
    public static void Interrupt(int group) => Assert.Equal(0, kill(-group, InterruptSignal));

    /// <summary>
    /// From now on, a process whose parent ends becomes a child of this one. Linux lets a process read the memory of its
    /// descendants only, and the broker leaves its parent behind.
    /// </summary>
    public static void AdoptOrphans()
    {
        if (OperatingSystem.IsLinux())
        {
            Assert.Equal(0, prctl(SetChildSubreaper, 1, 0, 0, 0));
        }
    }

    /// <summary>Removes the rest of an adopted process that has ended. The runtime does that only for those it started.</summary>
    public static void Collect(int process) => _ = waitpid(process, out _, NoWait);

    private static int Count(SafeFileHandle memory, long start, long end, byte[] pattern)
    {
        // Chunks overlap by one byte less than the pattern, so each copy is complete in exactly one of them.
        var count = 0;
        var chunk = new byte[ChunkSize + pattern.Length - 1];
        for (var at = start; at < end; at += ChunkSize)
        {
            int length;
            try
            {
                length = RandomAccess.Read(memory, chunk.AsSpan(0, (int)Math.Min(chunk.Length, end - at)), at);
            }
            catch (IOException)
            {
                continue; // a region the kernel reserves for itself
            }

            for (var rest = chunk.AsSpan(0, length); rest.IndexOf(pattern) is >= 0 and var found; rest = rest[(found + 1)..])
            {
                count++;
            }
        }

        return count;
    }

    /// <summary>The fields of the status line after the program name: state, parent, group, session and so on.</summary>
    private static string[]? StatusFields(int process) =>
        ReadText($"/proc/{process}/stat") is { } line ? line[(line.LastIndexOf(')') + 2)..].Split(' ') : null;

    private static string? ReadText(string file)
    {
        try
        {
            return File.ReadAllText(file);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    [DllImport("libc")]
    private static extern int prctl(int option, nuint argument2, nuint argument3, nuint argument4, nuint argument5);

    [DllImport("libc")]
    private static extern int kill(int process, int signal);

    [DllImport("libc")]
    private static extern int waitpid(int process, out int status, int options);
}
