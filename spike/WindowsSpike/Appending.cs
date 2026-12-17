using Microsoft.Win32.SafeHandles;
using Tdkd.Broker.Daemon;

namespace WindowsSpike;

/// <summary>Several processes that write lines to the end of one file at once, as two brokers do during a handover.</summary>
internal static class Appending
{
    private const int Processes = 4;
    private const int Lines = 3000;

    public static int Race(Arguments arguments, Report report)
    {
        foreach (var mode in (string[])["product", "append-right-only"])
        {
            var path = Path.Combine(arguments.Require("folder"), $"append-{mode}.log");
            File.WriteAllText(path, "");
            var children = Enumerable.Range(0, Processes)
                .Select(index => Spawner.Start(
                    $"\"{Environment.ProcessPath}\" append --mode {mode} --file {path} --id {index}", new SpawnOptions { Flags = Native.CreateNoWindow }))
                .ToList();
            var codes = children.Select(child => Spawner.WaitForExit(child.Process, 60_000)).ToList();
            var complete = File.ReadAllLines(path).Count(line => line.Length == 100 && line.EndsWith('.') && line[..^1].All(char.IsAsciiDigit));
            report.Add($"append.{mode}", $"{complete} complete lines of {Processes * Lines}, exit codes {string.Join(' ', codes)}");
        }

        return 0;
    }

    public static int Write(Arguments arguments, Report report)
    {
        var line = System.Text.Encoding.ASCII.GetBytes(new string((char)('0' + arguments.Number("id", 0)), 99) + ".\n");
        if (arguments.Require("mode") == "product")
        {
            using var file = AppendOnlyFile.Open(arguments.Require("file"));
            for (var count = 0; count < Lines; count++)
            {
                file.Append(line);
            }

            return 0;
        }

        const uint appendDataAndSynchronize = 0x100004;
        const uint shareReadWrite = 3;
        const uint openAlways = 4;
        var handle = Native.CreateFileW(arguments.Require("file"), appendDataAndSynchronize, shareReadWrite, 0, openAlways, 0x80, 0);
        Protection.Check(handle == -1 ? 0 : 1);
        using var target = new SafeFileHandle(handle, ownsHandle: true);
        for (var count = 0; count < Lines; count++)
        {
            // The offset means nothing: without the right to write data, the system puts every write at the end.
            RandomAccess.Write(target, line, 0);
        }

        return 0;
    }
}
