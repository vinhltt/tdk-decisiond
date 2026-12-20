using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Tdkd.TestSupport.Pty;

/// <summary>
/// What Windows tells everybody about every process. Nothing here opens a process, because the broker lets nobody open its own.
/// </summary>
[SupportedOSPlatform("windows")]
internal static unsafe partial class ProcessTable
{
    /// <summary>The process and everything it started that still runs.</summary>
    public static IReadOnlyList<int> FamilyOf(int root)
    {
        var parents = ReadParents();
        List<int> family = [root];
        for (var index = 0; index < family.Count; index++)
        {
            // The number of a process that ended is used again, so a process may even seem to be its own ancestor.
            family.AddRange(parents.Where(entry => entry.Parent == family[index] && !family.Contains(entry.Id))
                .Select(entry => entry.Id).ToList());
        }

        return family;
    }

    /// <summary>Name and threads. A thread that waits says what kind of thing it waits for.</summary>
    public static string Describe(int id)
    {
        try
        {
            using var process = Process.GetProcessById(id);
            var threads = process.Threads.Cast<ProcessThread>().Select(DescribeThread).CountBy(state => state)
                .OrderByDescending(state => state.Value).Select(state => $"{state.Value} {state.Key}");
            return $"{process.ProcessName} {id}: threads {string.Join(", ", threads)}";
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return $"process {id}: {exception.Message}";
        }
    }

    private static string DescribeThread(ProcessThread thread) =>
        thread.ThreadState == System.Diagnostics.ThreadState.Wait ? $"waiting ({thread.WaitReason})" : thread.ThreadState.ToString();

    private static List<(int Id, int Parent)> ReadParents()
    {
        const uint processes = 2; // TH32CS_SNAPPROCESS
        using var snapshot = CreateToolhelp32Snapshot(processes, 0);
        var entry = new Entry { Size = (uint)sizeof(Entry) };
        List<(int, int)> all = [];
        for (var found = Process32FirstW(snapshot, &entry); found != 0; found = Process32NextW(snapshot, &entry))
        {
            all.Add(((int)entry.Id, (int)entry.Parent));
        }

        return all;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Entry
    {
        public uint Size;
        public uint Usage;
        public uint Id;
        public nuint Heap;
        public uint Module;
        public uint Threads;
        public uint Parent;
        public int Priority;
        public uint Flags;
        public fixed char File[260];
    }

    [LibraryImport("kernel32", SetLastError = true)]
    private static partial SafeFileHandle CreateToolhelp32Snapshot(uint flags, uint process);

    [LibraryImport("kernel32", SetLastError = true)]
    private static partial int Process32FirstW(SafeFileHandle snapshot, Entry* entry);

    [LibraryImport("kernel32", SetLastError = true)]
    private static partial int Process32NextW(SafeFileHandle snapshot, Entry* entry);
}
