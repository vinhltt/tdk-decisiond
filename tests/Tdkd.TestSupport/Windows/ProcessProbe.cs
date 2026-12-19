using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Tdkd.TestSupport.Windows;

public enum MemoryOutcome
{
    Refused,
    ReadWithoutFinding,
    Found,
}

/// <summary>What a program of the same user gets when it opens a process. Each list names the rights that were granted.</summary>
/// <param name="Threads">Number of threads that were tried.</param>
/// <param name="ErrorMode">What Windows does when the process crashes, or null when it does not tell.</param>
public sealed record ProcessAccess(
    IReadOnlyList<string> ProcessRights, int Threads, IReadOnlyList<string> ThreadRights, IReadOnlyList<string> TokenRights,
    MemoryOutcome Memory, uint? ErrorMode);

/// <summary>Tries to open a process, its threads and its token with every right that leads to the memory of the process.</summary>
[SupportedOSPlatform("windows")]
public static unsafe class ProcessProbe
{
    private static readonly (string Name, uint Mask)[] RightsOnProcess =
    [
        ("create thread", 0x2), ("change memory", 0x8), ("read memory", 0x10), ("write memory", 0x20), ("copy handles", 0x40),
        ("create process", 0x80), ("set quota", 0x100), ("set information", 0x200), ("query information", 0x400),
        ("suspend", 0x800), ("read list", 0x20000), ("change list", 0x40000), ("change owner", 0x80000),
    ];

    private static readonly (string Name, uint Mask)[] RightsOnThread =
    [
        ("suspend", 0x2), ("read registers", 0x8), ("write registers", 0x10), ("set information", 0x20),
        ("query information", 0x40), ("set token", 0x80), ("impersonate", 0x100), ("direct impersonation", 0x200),
        ("read list", 0x20000), ("change list", 0x40000), ("change owner", 0x80000),
    ];

    private static readonly (string Name, uint Mask)[] RightsOnToken =
    [
        ("start programs", 0x1), ("duplicate", 0x2), ("impersonate", 0x4), ("change privileges", 0x20),
        ("change groups", 0x40), ("change defaults", 0x80), ("change list", 0x40000), ("change owner", 0x80000),
    ];

    private const uint QueryLimitedInformation = 0x1000;

    /// <summary>The processes that run exactly this file, the oldest first.</summary>
    public static IReadOnlyList<int> RunningFrom(string program)
    {
        program = Path.GetFullPath(program);
        var processes = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(program));
        try
        {
            return
            [
                .. processes.Where(process => string.Equals(FileOf(process.Id), program, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(process => process.StartTime).Select(process => process.Id),
            ];
        }
        finally
        {
            Array.ForEach(processes, process => process.Dispose());
        }
    }

    public static ProcessAccess Open(int processId, SentinelKey secret)
    {
        using var process = Process.GetProcessById(processId);
        var threads = process.Threads.Cast<ProcessThread>().Select(thread => (uint)thread.Id).ToList();
        var id = (uint)processId;
        return new ProcessAccess(
            Granted(RightsOnProcess, mask =>
            {
                using var handle = WindowsCalls.OpenProcess(mask, 0, id);
                return !handle.IsInvalid;
            }),
            threads.Count,
            Granted(RightsOnThread, mask => threads.Any(thread => CanOpenThread(mask, thread))),
            Granted(RightsOnToken, mask => CanOpenToken(mask, id)),
            Search(id, secret),
            ReadErrorMode(id));
    }

    /// <summary>Asks Windows to write the whole memory of a process to a file, as crash reporters and the task manager do.</summary>
    /// <returns>False when Windows does not open the process for that.</returns>
    public static bool TryDump(int processId, string path)
    {
        const uint queryAndRead = 0x410; // PROCESS_QUERY_INFORMATION, PROCESS_VM_READ
        const uint allMemory = 0x2; // MiniDumpWithFullMemory
        using var process = WindowsCalls.OpenProcess(queryAndRead, 0, (uint)processId);
        if (process.IsInvalid)
        {
            return false;
        }

        using var file = File.OpenHandle(path, FileMode.CreateNew, FileAccess.ReadWrite);
        WindowsCalls.Require(WindowsCalls.MiniDumpWriteDump(process, (uint)processId, file, allMemory, 0, 0, 0));
        return true;
    }

    private static List<string> Granted((string Name, uint Mask)[] rights, Func<uint, bool> canOpen) =>
        [.. rights.Where(right => canOpen(right.Mask)).Select(right => right.Name)];

    private static bool CanOpenThread(uint mask, uint thread)
    {
        var handle = WindowsCalls.OpenThread(mask, 0, thread);
        return handle != 0 && WindowsCalls.CloseHandle(handle) != 0;
    }

    private static bool CanOpenToken(uint mask, uint processId)
    {
        using var process = OpenWithLimitedRights(processId);
        var isGranted = WindowsCalls.OpenProcessToken(process, mask, out var token) != 0;
        token.Dispose();
        return isGranted;
    }

    /// <summary>The probe has to be able to ask at all; otherwise a refusal would only show that the process is gone.</summary>
    private static SafeProcessHandle OpenWithLimitedRights(uint processId)
    {
        var process = WindowsCalls.OpenProcess(QueryLimitedInformation, 0, processId);
        return process.IsInvalid ? throw new Win32Exception(Marshal.GetLastPInvokeError()) : process;
    }

    private static string? FileOf(int processId)
    {
        using var process = WindowsCalls.OpenProcess(QueryLimitedInformation, 0, (uint)processId);
        if (process.IsInvalid)
        {
            return null;
        }

        var name = new char[1024];
        var length = (uint)name.Length;
        fixed (char* pointer = name)
        {
            return WindowsCalls.QueryFullProcessImageNameW(process, 0, pointer, ref length) != 0
                ? new string(name, 0, (int)length)
                : null;
        }
    }

    private static uint? ReadErrorMode(uint processId)
    {
        const int defaultHardErrorMode = 12; // ProcessDefaultHardErrorMode
        using var process = OpenWithLimitedRights(processId);
        return WindowsCalls.NtQueryInformationProcess(process, defaultHardErrorMode, out var mode, sizeof(uint), 0) == 0
            ? mode
            : null;
    }

    /// <summary>Looks for the secret in everything that the process has in memory, as ASCII and as UTF-16.</summary>
    private static MemoryOutcome Search(uint processId, SentinelKey secret)
    {
        const uint queryAndRead = 0x410; // PROCESS_QUERY_INFORMATION, PROCESS_VM_READ
        const uint committed = 0x1000;
        const uint noAccessOrGuard = 0x101;
        using var process = WindowsCalls.OpenProcess(queryAndRead, 0, processId);
        if (process.IsInvalid)
        {
            return MemoryOutcome.Refused;
        }

        var inUtf16 = Encoding.Unicode.GetBytes(secret.Value);
        nuint address = 0;
        while (WindowsCalls.VirtualQueryEx(process, address, out var region, (nuint)sizeof(WindowsCalls.MemoryRegion)) != 0)
        {
            address = region.Base + region.Size;
            if (region.State != committed || (region.Protect & noAccessOrGuard) != 0)
            {
                continue;
            }

            var content = new byte[region.Size];
            fixed (byte* pointer = content)
            {
                _ = WindowsCalls.ReadProcessMemory(process, region.Base, pointer, region.Size, out var count);
                var read = content.AsSpan(0, (int)count);
                if (secret.IsIn(read) || read.IndexOf(inUtf16) >= 0)
                {
                    return MemoryOutcome.Found;
                }
            }
        }

        return MemoryOutcome.ReadWithoutFinding;
    }
}
