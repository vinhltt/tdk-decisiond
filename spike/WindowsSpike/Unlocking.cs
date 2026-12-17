using System.Collections;
using System.Diagnostics;
using System.Runtime;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace WindowsSpike;

/// <summary>Two ways to get from the command the user types to a process in the background that holds the key.</summary>
internal static class Unlocking
{
    private const int StandardInput = -10;
    private const int StandardOutput = -11;
    private const int StandardError = -12;

    // Prefer System32 for every DLL, no DLL from a network share, no legacy extension points such as window hooks.
    private const ulong Mitigations = (1ul << 60) | (1ul << 52) | (1ul << 32);

    private static readonly string[] KeptVariables =
        ["SystemRoot", "SystemDrive", "USERPROFILE", "LOCALAPPDATA", "USERNAME", "USERDOMAIN", "TEMP", "TMP"];

    private static Dictionary<string, string> CleanEnvironment() =>
        Environment.GetEnvironmentVariables().Cast<DictionaryEntry>()
            .Where(entry => KeptVariables.Contains((string)entry.Key, StringComparer.OrdinalIgnoreCase))
            .ToDictionary(entry => (string)entry.Key, entry => (string)entry.Value!, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// A launcher that never sees a secret. The process it starts is protected from its first moment, has a clean environment,
    /// asks at the same console, and later leaves that console.
    /// </summary>
    public static int Launch(Arguments arguments, Report report)
    {
        var isStrict = !arguments.Has("unprotected");

        // The writing end of an anonymous pipe is opened by name, so with the strict default list CreatePipe would fail.
        var (readyRead, readyWrite) = Spawner.CreatePipe();
        if (isStrict)
        {
            Protection.Apply(Native.GetCurrentProcess(), Protection.WithoutOwnerRights);
            Protection.Apply(Native.GetCurrentThread(), Protection.ForNewObjects);
            Protection.SetDefaultList(Protection.ForNewObjects);
        }

        report.Add("launcher.milliseconds-from-start-to-list",
            (DateTime.Now - Process.GetCurrentProcess().StartTime).TotalMilliseconds);

        report.Try("launcher.pipe-after-list", () =>
        {
            var (read, write) = Spawner.CreatePipe();
            _ = Native.CloseHandle(read);
            _ = Native.CloseHandle(write);
            return "ok";
        });
        var standard = new[] { StandardInput, StandardOutput, StandardError }.Select(Native.GetStdHandle).ToArray();
        List<nint> handles = [Spawner.Inheritable(readyWrite)];
        foreach (var handle in standard.Where(handle => handle is not 0 and not -1).Distinct())
        {
            handles.Add(Spawner.Inheritable(handle));
        }

        var command = new StringBuilder($"\"{Environment.ProcessPath}\" unlock-child --ready-handle {readyWrite}");
        foreach (var name in (string[])["out", "truth", "name", "seconds", "stay-attached"])
        {
            if (arguments.Get(name) is { } value)
            {
                command.Append(System.Globalization.CultureInfo.InvariantCulture, $" --{name} {value}");
            }
        }

        report.Add("launcher.step", "create the process");
        var child = Spawner.Start(command.ToString(), new SpawnOptions
        {
            Handles = handles,
            Environment = isStrict ? CleanEnvironment() : null,
            ProcessList = isStrict ? Protection.WithoutOwnerRights : null,
            ThreadList = isStrict ? Protection.ForNewObjects : null,
            Mitigations = isStrict ? Mitigations : 0,
            Flags = Native.CreateSuspended,
            Standard = (standard[0], standard[1], standard[2]),
        });

        report.Add("launcher.step", "exchange the handles");

        // The handles of a creator carry every right, whatever the list says, so they are exchanged before the child runs.
        Protection.Check(Native.DuplicateHandle(
            Native.GetCurrentProcess(), child.Process, Native.GetCurrentProcess(), out var waitOnly,
            Native.Synchronize | Native.ProcessQueryLimitedInformation, 0, 0));
        _ = Native.CloseHandle(child.Process);
        _ = Native.ResumeThread(child.Thread);
        _ = Native.CloseHandle(child.Thread);
        _ = Native.CloseHandle(readyWrite);
        report.Add("launcher.child-pid", child.ProcessId);

        using var ready = new FileStream(new SafeFileHandle(readyRead, true), FileAccess.Read, 0);
        int signal;
        try
        {
            signal = ready.ReadByte();
        }
        catch (IOException)
        {
            signal = -1;
        }

        if (signal == 1)
        {
            report.Add("launcher.result", "the child is ready, the launcher ends");
            return 0;
        }

        var code = Spawner.WaitForExit(waitOnly, 10_000);
        report.Add("launcher.result", $"the child ended with {code}");
        return (int)(code ?? 1);
    }

    /// <summary>One combination of the protections a launcher may use, to find the one that does not work.</summary>
    public static int TryVariant(Arguments arguments, Report report)
    {
        if (arguments.Has("own-process"))
        {
            Protection.Apply(Native.GetCurrentProcess(), Protection.WithoutOwnerRights);
        }

        if (arguments.Has("own-thread"))
        {
            Protection.Apply(Native.GetCurrentThread(), Protection.ForNewObjects);
        }

        if (arguments.Has("default-list"))
        {
            Protection.SetDefaultList(Protection.ForNewObjects);
        }

        report.Try("variant.result", () =>
        {
            var child = Spawner.Start($"\"{Environment.ProcessPath}\" check-start", new SpawnOptions
            {
                ProcessList = arguments.Has("child-lists") ? Protection.WithoutOwnerRights : null,
                ThreadList = arguments.Has("child-lists") ? Protection.ForNewObjects : null,
                Mitigations = arguments.Get("mitigations") is { } value ? Convert.ToUInt64(value, 16) : 0,
                Flags = arguments.Has("detached") ? Native.DetachedProcess : 0,
                Environment = arguments.Has("clean") ? CleanEnvironment() : null,
            });
            return $"created, exit {Spawner.WaitForExit(child.Process, 10_000)?.ToString("X8", System.Globalization.CultureInfo.InvariantCulture) ?? "never"}";
        });
        return 0;
    }

    /// <summary>Runs another experiment in a process that has the mitigations from its start.</summary>
    public static int RunMitigated(Arguments arguments, Report report)
    {
        var child = Spawner.Start(
            $"\"{Environment.ProcessPath}\" {arguments.Rest()} --out {arguments.Require("out")}", new SpawnOptions { Mitigations = Mitigations });
        report.Add("mitigated.exit", Spawner.WaitForExit(child.Process, 60_000));
        return 0;
    }

    public static async Task<int> LaunchedAsync(Arguments arguments, Report report)
    {
        report.Add("child.variables", string.Join(' ', Environment.GetEnvironmentVariables().Keys.Cast<string>().Order()));
        report.Add("child.server-gc", GCSettings.IsServerGC);
        Console.WriteLine("This line of the child goes to the standard output of the launcher.");
        var secret = Terminal.ReadSecret("Vault passphrase: ");
        Memory.Keep(secret);
        if (arguments.Get("truth") is { } truth)
        {
            await File.WriteAllBytesAsync(truth, secret);
        }

        var stop = new TaskCompletionSource();
        await using var server = Pipes.Build(
            arguments.Require("name"), Pipes.SecurityFor(null, refuseNetwork: true), report, $"unlocked by {Environment.ProcessId}",
            stop.SetResult);
        await server.StartAsync();

        // Collections move and suspend threads; that has to work although nobody may open them.
        GC.Collect();
        LeaveConsole();
        report.Add("child.console-after-leaving", Terminal.Describe());
        using (var ready = new FileStream(
            new SafeFileHandle(arguments.Number("ready-handle", 0), true), FileAccess.Write, 0))
        {
            ready.WriteByte(1);
        }

        await Task.WhenAny(stop.Task, Task.Delay(TimeSpan.FromSeconds(arguments.Number("seconds", 60))));
        report.Add("child.end", stop.Task.IsCompleted ? "locked" : "time is up");
        Memory.KeepAlive();
        return 0;
    }

    /// <summary>Closes the standard streams and the console, so that nobody waits for this process and no window can end it.</summary>
    private static void LeaveConsole()
    {
        Console.SetOut(TextWriter.Null);
        Console.SetError(TextWriter.Null);
        foreach (var which in (int[])[StandardInput, StandardOutput, StandardError])
        {
            var handle = Native.GetStdHandle(which);
            _ = Native.SetStdHandle(which, 0);
            if (handle is not 0 and not -1)
            {
                _ = Native.CloseHandle(handle);
            }
        }

        _ = Native.FreeConsole();
    }

    /// <summary>The other way: the process that knows the key hands it to a detached child through an inherited pipe.</summary>
    public static int HandOver(Arguments arguments, Report report)
    {
        var key = Sentinel.Create();
        File.WriteAllBytes(arguments.Require("truth"), key);
        var before = Directory.GetFiles(@"\\.\pipe\").ToHashSet(StringComparer.OrdinalIgnoreCase);
        var (read, write) = Spawner.CreatePipe();
        var (strayRead, strayWrite) = Spawner.CreatePipe();
        report.Add("handover.new-pipe-names", string.Join(' ', Directory.GetFiles(@"\\.\pipe\").Where(name => !before.Contains(name))));

        var options = new SpawnOptions
        {
            Handles = [Spawner.Inheritable(read)],
            Flags = Native.DetachedProcess,
            Environment = CleanEnvironment(),
        };
        if (arguments.Has("strict"))
        {
            Protection.SetDefaultList(Protection.ForNewObjects);
            options = options with { ProcessList = Protection.WithoutOwnerRights, ThreadList = Protection.ForNewObjects };
        }

        // Inheritable, but not on the list of handles for the child.
        Spawner.Inheritable(strayRead);
        var child = Spawner.Start(
            $"\"{Environment.ProcessPath}\" receive-key --handle {read} --stray {strayRead} --out {arguments.Require("child-out")} "
            + $"--seconds {arguments.Number("seconds", 40)}",
            options);
        _ = Native.CloseHandle(read);
        using (var pipe = new FileStream(new SafeFileHandle(write, true), FileAccess.Write, 0))
        {
            pipe.Write(key);
        }

        _ = Native.CloseHandle(strayRead);
        _ = Native.CloseHandle(strayWrite);
        report.Add("handover.child-pid", child.ProcessId);
        report.Add("handover.key-hash", Sentinel.HashOf(key));
        report.Add("handover.child-still-runs", Spawner.WaitForExit(child.Process, 1500) is null);
        return 0;
    }

    public static int ReceiveKey(Arguments arguments, Report report)
    {
        var key = GC.AllocateArray<byte>(256, pinned: true);
        var length = 0;
        using (var pipe = new FileStream(new SafeFileHandle(arguments.Number("handle", 0), true), FileAccess.Read, 0))
        {
            int count;
            while ((count = pipe.Read(key, length, key.Length - length)) > 0)
            {
                length += count;
            }
        }

        Memory.Keep(key);
        var text = Encoding.ASCII.GetString(key, 0, length);
        report.Add("receive.key-hash", Sentinel.HashOf(key.AsSpan(0, length)));
        report.Add("receive.key-in-command-line", Environment.CommandLine.Contains(text, StringComparison.Ordinal));
        report.Add("receive.key-in-environment", Environment.GetEnvironmentVariables().Values.Cast<string>().Contains(text));
        report.Add("receive.stray-handle", Native.GetHandleInformation(arguments.Number("stray", 0), out _) != 0 ? "INHERITED" : "not inherited");
        report.Add("receive.console", Terminal.Describe());
        Thread.Sleep(TimeSpan.FromSeconds(arguments.Number("seconds", 40)));
        Memory.KeepAlive();
        return 0;
    }
}
