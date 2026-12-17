using System.Diagnostics;
using System.Runtime.InteropServices;

namespace WindowsSpike;

/// <summary>A process that holds a sentinel, and a program that tries to read it from outside.</summary>
internal static unsafe class Memory
{
    private static byte[] s_held = [];
    private static bool s_useDebugPrivilege;

    public static void Keep(byte[] secret) => s_held = secret;

    public static void KeepAlive() => GC.KeepAlive(s_held);

    /// <summary>Holds a sentinel behind one of the access lists until it is killed.</summary>
    public static int Hold(Arguments arguments, Report report)
    {
        var arm = arguments.Require("arm");
        Keep(Sentinel.Create());
        File.WriteAllBytes(arguments.Require("truth"), s_held);
        if (arguments.Get("go") is { } go)
        {
            File.WriteAllText(arguments.Require("ready") + ".waiting", "waiting");
            Wait.Until(() => File.Exists(go), 20_000);
        }

        switch (arm)
        {
            case "default":
                break;
            case "no-memory-access":
                Protection.Apply(Native.GetCurrentProcess(), Protection.WithoutMemoryAccess);
                break;
            case "no-owner-rights":
                Protection.Apply(Native.GetCurrentProcess(), Protection.WithoutOwnerRights);
                break;
            default:
                throw new ArgumentException(arm);
        }

        var age = DateTime.Now - Process.GetCurrentProcess().StartTime;
        report.Add("hold.arm", arm);
        report.Add("hold.milliseconds-from-start-to-list", age.TotalMilliseconds);
        File.WriteAllText(arguments.Require("ready"), "ready");
        Thread.Sleep(TimeSpan.FromSeconds(arguments.Number("seconds", 60)));
        KeepAlive();
        return 0;
    }

    /// <summary>Tries every way to the memory of another process and looks for the sentinel in what it gets.</summary>
    public static int Probe(Arguments arguments, Report report)
    {
        var processId = (uint)arguments.Number("pid", 0);
        var sentinel = Wait.ReadFile(arguments.Require("truth"), 5000)
            ?? throw new InvalidOperationException("The sentinel to look for is missing");
        // PowerShell turns the privilege on, and a child inherits that, so it is set either way.
        s_useDebugPrivilege = arguments.Has("debug-privilege");
        report.Try("SeDebugPrivilege", () => Protection.SetDebugPrivilege(s_useDebugPrivilege));

        Probe(report, processId, sentinel);
        if (arguments.Has("reopen"))
        {
            report.Try("reopen.WRITE_DAC", () => Reopen(processId));
            report.Try("reopen.dump", () => Dump(processId, sentinel));
        }

        return 0;
    }

    public static void Probe(Report report, uint processId, byte[] sentinel)
    {
        (string Name, uint Right)[] rights =
        [
            ("QUERY_LIMITED_INFORMATION", Native.ProcessQueryLimitedInformation),
            ("VM_READ", Native.ProcessVmRead),
            ("VM_WRITE", Native.ProcessVmWrite | Native.ProcessVmOperation),
            ("DUP_HANDLE", Native.ProcessDupHandle),
            ("CREATE_THREAD", Native.ProcessCreateThread),
            ("READ_CONTROL", Native.ReadControl),
            ("WRITE_DAC", Native.WriteDac),
            ("WRITE_OWNER", Native.WriteOwner),
            ("ALL_ACCESS", Native.ProcessAllAccess),
        ];
        foreach (var (name, right) in rights)
        {
            report.Try($"OpenProcess.{name}", () => OpenAndClose(right, processId));
        }

        report.Try("OpenThread.ALL_ACCESS", () => CountThreads(processId, Native.ThreadAllAccess));
        report.Try("OpenThread.SET_CONTEXT", () => CountThreads(processId, Native.ThreadSetContext));
        report.Try("OpenProcessToken.ADJUST_DEFAULT", () => OpenToken(processId, 0x80));
        report.Try("OpenProcessToken.WRITE_DAC", () => OpenToken(processId, Native.WriteDac));
        report.Try("ReadProcessMemory", () => ReadAll(processId, sentinel));
        report.Try("MiniDumpWriteDump", () => Dump(processId, sentinel));
    }

    /// <summary>Opens the process for reading, and reads with that handle only after the target changed its list.</summary>
    public static string ReadWithOldHandle(uint processId, byte[] sentinel, Action tighten)
    {
        var process = Native.OpenProcess(Native.ProcessVmRead | Native.ProcessQueryInformation, 0, processId);
        if (process == 0)
        {
            return Native.Outcome(false);
        }

        tighten();
        try
        {
            var now = OpenAndClose(Native.ProcessVmRead, processId);
            return $"{Scan(process, sentinel)}; a new handle: {now}";
        }
        finally
        {
            _ = Native.CloseHandle(process);
        }
    }

    private static string OpenAndClose(uint right, uint processId)
    {
        var process = Native.OpenProcess(right, 0, processId);
        var outcome = Native.Outcome(process != 0);
        if (process != 0)
        {
            _ = Native.CloseHandle(process);
        }

        return outcome;
    }

    /// <summary>Who can change the default list of the token decides who may open the threads that start later.</summary>
    private static string OpenToken(uint processId, uint right)
    {
        var process = Native.OpenProcess(Native.ProcessQueryLimitedInformation, 0, processId);
        if (process == 0)
        {
            return $"OpenProcess: {Native.Outcome(false)}";
        }

        var isOpen = Native.OpenProcessToken(process, right, out var token) != 0;
        var outcome = Native.Outcome(isOpen);
        _ = Native.CloseHandle(process);
        if (isOpen)
        {
            _ = Native.CloseHandle(token);
        }

        return outcome;
    }

    private static string CountThreads(uint processId, uint right)
    {
        using var process = Process.GetProcessById((int)processId);
        var threads = process.Threads.Cast<ProcessThread>().Select(thread => thread.Id).ToList();

        // The Process class of .NET turns the privilege on by itself when the token has it.
        _ = Protection.SetDebugPrivilege(s_useDebugPrivilege);
        var opened = 0;
        foreach (var id in threads)
        {
            var thread = Native.OpenThread(right, 0, (uint)id);
            if (thread != 0)
            {
                opened++;
                _ = Native.CloseHandle(thread);
            }
        }

        return $"{opened} of {threads.Count} threads opened";
    }

    private static string ReadAll(uint processId, byte[] sentinel)
    {
        var process = Native.OpenProcess(Native.ProcessVmRead | Native.ProcessQueryInformation, 0, processId);
        if (process == 0)
        {
            return $"denied: {Native.Outcome(false)}";
        }

        try
        {
            return Scan(process, sentinel);
        }
        finally
        {
            _ = Native.CloseHandle(process);
        }
    }

    private static string Scan(nint process, byte[] sentinel)
    {
        const uint committed = 0x1000;
        const uint guarded = 0x100;
        const uint noAccess = 0x1;
        var buffer = new byte[1024 * 1024];
        nuint address = 0;
        long total = 0;
        while (Native.VirtualQueryEx(process, address, out var region, (nuint)sizeof(Native.MemoryRegion)) != 0)
        {
            if (region.State == committed && (region.Protect & (guarded | noAccess)) == 0)
            {
                for (nuint offset = 0; offset < region.Size; offset += (nuint)(buffer.Length - sentinel.Length))
                {
                    nuint read;
                    fixed (byte* target = buffer)
                    {
                        _ = Native.ReadProcessMemory(
                            process, region.Base + offset, target, nuint.Min((nuint)buffer.Length, region.Size - offset), out read);
                    }

                    total += (long)read;
                    if (buffer.AsSpan(0, (int)read).IndexOf(sentinel) >= 0)
                    {
                        return $"SENTINEL READ after {total / 1024} KiB";
                    }
                }
            }

            address = region.Base + region.Size;
        }

        return $"opened, {total / 1024} KiB read, no sentinel";
    }

    private static string Dump(uint processId, byte[] sentinel)
    {
        const uint fullMemory = 2;
        var process = Native.OpenProcess(Native.ProcessVmRead | Native.ProcessQueryInformation, 0, processId);
        if (process == 0)
        {
            return $"denied: OpenProcess {Native.Outcome(false)}";
        }

        var path = Path.Combine(Path.GetTempPath(), $"spike-{Guid.NewGuid():N}.dmp");
        try
        {
            using (var file = File.OpenHandle(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read))
            {
                if (Native.MiniDumpWriteDump(process, processId, file, fullMemory, 0, 0, 0) == 0)
                {
                    return $"denied: MiniDumpWriteDump {Native.Outcome(false)}";
                }
            }

            var size = new FileInfo(path).Length / 1024;
            return Sentinel.IsInFile(path, sentinel) ? $"SENTINEL IN DUMP of {size} KiB" : $"dump of {size} KiB, no sentinel";
        }
        finally
        {
            _ = Native.CloseHandle(process);
            File.Delete(path);
        }
    }

    /// <summary>What an owner may try: give itself the memory rights back.</summary>
    private static string Reopen(uint processId)
    {
        var process = Native.OpenProcess(Native.WriteDac, 0, processId);
        if (process == 0)
        {
            return $"denied: {Native.Outcome(false)}";
        }

        try
        {
            Protection.Apply(process, "D:P(A;;GA;;;WD)");
            return "ok, the list was replaced";
        }
        finally
        {
            _ = Native.CloseHandle(process);
        }
    }
}
