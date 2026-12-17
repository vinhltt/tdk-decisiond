using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Tdkd.TestSupport.Sockets;

namespace Tdkd.TestSupport.Memory;

/// <summary>The process behind <see cref="DaemonProbe"/>.</summary>
internal static class DaemonProbeProgram
{
    private const int ChunkBytes = 1 << 20;

    public static int Run(string optionsFile)
    {
        if (!OperatingSystem.IsLinux())
        {
            throw new PlatformNotSupportedException("The memory probes are written for Linux");
        }

        var options = JsonSerializer.Deserialize<DaemonProbeOptions>(File.ReadAllText(optionsFile))!;
        LinuxCalls.AdoptOrphans();

        // The broker inherits this limit, so an unprotected one would be dumped in full.
        LinuxCalls.RaiseCoreLimit();

        var exitCode = RunToEnd(options.Broker, options.BrokerArguments);
        if (exitCode != 0)
        {
            return exitCode;
        }

        exitCode = RunToEnd(options.Warmup[0], options.Warmup.Skip(1));
        if (exitCode != 0)
        {
            return exitCode;
        }

        var daemon = UnixSocketPeer.ProcessIdOf(options.SocketPath);
        var report = new DaemonProbeReport(
            daemon,
            File.Exists("/proc/sys/kernel/yama/ptrace_scope")
                ? File.ReadAllText("/proc/sys/kernel/yama/ptrace_scope").Trim()
                : "none",
            SoftCoreLimitOf(daemon),
            Probe(daemon, ReadSecret(options.KeyFile), ReadSecret(options.MarkerFile)));
        File.WriteAllText(options.ReportFile, JsonSerializer.Serialize(report));

        if (options.Debugger is not null)
        {
            // Takes the place of this process instead of being a child, because only an ancestor of the daemon may trace it.
            LinuxCalls.Execute(
                options.Debugger,
                "-nx", "-batch", "-p", daemon.ToString(CultureInfo.InvariantCulture),
                "-ex", $"generate-core-file {options.CoreFile}");
        }

        return 0;
    }

    private static byte[] ReadSecret(string file) => Encoding.ASCII.GetBytes(File.ReadAllText(file).Trim());

    private static int RunToEnd(string fileName, IEnumerable<string> arguments)
    {
        using var process = Process.Start(new ProcessStartInfo(fileName, arguments) { UseShellExecute = false })!;
        process.WaitForExit();
        return process.ExitCode;
    }

    private static ulong SoftCoreLimitOf(int process)
    {
        var line = File.ReadLines($"/proc/{process}/limits")
            .Single(line => line.StartsWith("Max core file size", StringComparison.Ordinal));
        var soft = line["Max core file size".Length..].Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];
        return soft == "unlimited" ? ulong.MaxValue : ulong.Parse(soft, CultureInfo.InvariantCulture);
    }

    private static List<ProbeOutcome> Probe(int daemon, byte[] key, byte[] marker)
    {
        // Without a map there is no address to read. The kernel checks the right to read before the address, so any address
        // shows whether the read is refused.
        var regions = new List<(long Start, long End)>();
        long? keyAddress = null;
        return
        [
            Attempt(DaemonProbe.EnvironmentFile, () =>
            {
                var content = File.ReadAllBytes($"/proc/{daemon}/environ");
                return (content.AsSpan().IndexOf(marker) >= 0, $"{content.Length} bytes");
            }),
            Attempt(DaemonProbe.MemoryMap, () =>
            {
                regions.AddRange(ReadWritableRegions(daemon));
                return (regions.Count > 0, $"{regions.Count} writable regions");
            }),
            Attempt(DaemonProbe.MemoryFile, () =>
            {
                keyAddress = FindKey(daemon, regions, key, out var scanned);
                return (keyAddress is not null, $"{scanned >> 20} MiB scanned");
            }),
            Attempt(DaemonProbe.ProcessRead, () =>
            {
                var read = LinuxCalls.ReadMemory(daemon, keyAddress ?? 0x10000, key.Length * sizeof(char));
                return (IsKey(read, key), $"{read.Length} bytes");
            }),
            Attempt(DaemonProbe.Trace, () =>
            {
                var word = LinuxCalls.TraceAndReadWord(daemon, keyAddress ?? 0x10000);
                return (StartsKey(word, key), "attached");
            }),
        ];
    }

    private static ProbeOutcome Attempt(string probe, Func<(bool Found, string Detail)> read)
    {
        try
        {
            var (found, detail) = read();
            return new ProbeOutcome(probe, Refused: false, found, detail);
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or IOException or Win32Exception)
        {
            return new ProbeOutcome(probe, Refused: true, Found: false, exception.Message);
        }
    }

    private static IEnumerable<(long Start, long End)> ReadWritableRegions(int process) =>
        File.ReadAllLines($"/proc/{process}/maps")
            .Select(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Where(fields => fields[1].StartsWith("rw", StringComparison.Ordinal))
            .Select(fields => fields[0].Split('-'))
            .Select(ends => (long.Parse(ends[0], NumberStyles.HexNumber), long.Parse(ends[1], NumberStyles.HexNumber)));

    /// <summary>Looks for the key as bytes and as .NET text, which is how the HTTP client needs it.</summary>
    private static long? FindKey(int process, List<(long Start, long End)> regions, byte[] key, out long scanned)
    {
        scanned = 0;
        byte[][] forms = [key, Encoding.Unicode.GetBytes(Encoding.ASCII.GetString(key))];
        var buffer = new byte[ChunkBytes + forms[1].Length];
        using var memory = File.OpenHandle($"/proc/{process}/mem");
        foreach (var (start, end) in regions)
        {
            for (var at = start; at < end; at += ChunkBytes)
            {
                int count;
                try
                {
                    count = RandomAccess.Read(memory, buffer.AsSpan(0, (int)Math.Min(buffer.Length, end - at)), at);
                }
                catch (IOException)
                {
                    break; // A region that cannot be read although the map lists it, such as [vvar].
                }

                scanned += count;
                foreach (var form in forms)
                {
                    if (buffer.AsSpan(0, count).IndexOf(form) is >= 0 and var found)
                    {
                        return at + found;
                    }
                }
            }
        }

        return null;
    }

    private static bool IsKey(byte[] read, byte[] key) =>
        read.AsSpan().StartsWith(key) || read.AsSpan().StartsWith(Encoding.Unicode.GetBytes(Encoding.ASCII.GetString(key)));

    private static bool StartsKey(byte[] word, byte[] key) =>
        key.AsSpan().StartsWith(word) || Encoding.Unicode.GetBytes(Encoding.ASCII.GetString(key)).AsSpan().StartsWith(word);
}
