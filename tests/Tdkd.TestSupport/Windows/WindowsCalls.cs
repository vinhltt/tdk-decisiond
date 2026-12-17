using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Tdkd.TestSupport.Windows;

/// <summary>The Windows calls that only tests need. A result of zero means failure.</summary>
[SupportedOSPlatform("windows")]
internal static unsafe partial class WindowsCalls
{
    public static void Require(int result)
    {
        if (result == 0)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct StartupInfo
    {
        public uint Size;
        public char* Reserved;
        public char* Desktop;
        public char* Title;
        public uint X;
        public uint Y;
        public uint Width;
        public uint Height;
        public uint Columns;
        public uint Rows;
        public uint Fill;
        public uint Flags;
        public ushort ShowWindow;
        public ushort ReservedSize;
        public byte* ReservedBytes;
        public nint StandardInput;
        public nint StandardOutput;
        public nint StandardError;
        public void* Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ProcessInformation
    {
        public nint Process;
        public nint Thread;
        public uint ProcessId;
        public uint ThreadId;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MemoryRegion
    {
        public nuint Base;
        public nuint AllocationBase;
        public uint AllocationProtect;
        public ushort Partition;
        public nuint Size;
        public uint State;
        public uint Protect;
        public uint Type;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ProcessEntry
    {
        public uint Size;
        public uint Usage;
        public uint ProcessId;
        public nuint HeapId;
        public uint ModuleId;
        public uint Threads;
        public uint ParentProcessId;
        public int Priority;
        public uint Flags;
        public fixed char FileName[260];
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ThreadEntry
    {
        public uint Size;
        public uint Usage;
        public uint ThreadId;
        public uint ProcessId;
        public int BasePriority;
        public int PriorityChange;
        public uint Flags;
    }

    [LibraryImport("kernel32", SetLastError = true)]
    public static partial int CreatePipe(out SafeFileHandle read, out SafeFileHandle write, nint attributes, uint size);

    [LibraryImport("kernel32")]
    public static partial int CreatePseudoConsole(uint size, SafeFileHandle input, SafeFileHandle output, uint flags, out nint console);

    [LibraryImport("kernel32")]
    public static partial void ClosePseudoConsole(nint console);

    [LibraryImport("kernel32", SetLastError = true)]
    public static partial nint GetStdHandle(int stream);

    [LibraryImport("kernel32", SetLastError = true)]
    public static partial int SetHandleInformation(nint handle, uint mask, uint flags);

    [LibraryImport("kernel32", SetLastError = true)]
    public static partial int InitializeProcThreadAttributeList(byte* list, uint count, uint flags, ref nuint size);

    [LibraryImport("kernel32", SetLastError = true)]
    public static partial int UpdateProcThreadAttribute(
        byte* list, uint flags, nint attribute, void* value, nuint size, nint previous, nint returnSize);

    [LibraryImport("kernel32")]
    public static partial void DeleteProcThreadAttributeList(byte* list);

    [LibraryImport("kernel32", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial int CreateProcessW(
        string? program, char* commandLine, nint process, nint thread, int inheritHandles, uint flags, char* environment,
        string? directory, StartupInfo* startup, out ProcessInformation information);

    [LibraryImport("kernel32", SetLastError = true)]
    public static partial int CloseHandle(nint handle);

    [LibraryImport("kernel32", SetLastError = true)]
    public static partial uint WaitForSingleObject(SafeProcessHandle process, uint milliseconds);

    [LibraryImport("kernel32", SetLastError = true)]
    public static partial int GetExitCodeProcess(SafeProcessHandle process, out uint exitCode);

    [LibraryImport("kernel32", SetLastError = true)]
    public static partial int TerminateProcess(SafeProcessHandle process, uint exitCode);

    [LibraryImport("kernel32", SetLastError = true)]
    public static partial SafeProcessHandle OpenProcess(uint access, int inherit, uint processId);

    [LibraryImport("kernel32", SetLastError = true)]
    public static partial nint OpenThread(uint access, int inherit, uint threadId);

    [LibraryImport("advapi32", SetLastError = true)]
    public static partial int OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);

    [LibraryImport("kernel32", SetLastError = true)]
    public static partial nuint VirtualQueryEx(SafeProcessHandle process, nuint address, out MemoryRegion region, nuint length);

    [LibraryImport("kernel32", SetLastError = true)]
    public static partial int ReadProcessMemory(SafeProcessHandle process, nuint address, byte* buffer, nuint size, out nuint read);

    [LibraryImport("ntdll")]
    public static partial int NtQueryInformationProcess(
        SafeProcessHandle process, int kind, out uint information, uint length, nint returnLength);

    [LibraryImport("kernel32", SetLastError = true)]
    public static partial SafeFileHandle CreateToolhelp32Snapshot(uint flags, uint processId);

    [LibraryImport("kernel32", SetLastError = true)]
    public static partial int Process32FirstW(SafeFileHandle snapshot, ref ProcessEntry entry);

    [LibraryImport("kernel32", SetLastError = true)]
    public static partial int Process32NextW(SafeFileHandle snapshot, ref ProcessEntry entry);

    [LibraryImport("kernel32", SetLastError = true)]
    public static partial int Thread32First(SafeFileHandle snapshot, ref ThreadEntry entry);

    [LibraryImport("kernel32", SetLastError = true)]
    public static partial int Thread32Next(SafeFileHandle snapshot, ref ThreadEntry entry);

    [LibraryImport("kernel32", SetLastError = true)]
    public static partial int QueryFullProcessImageNameW(SafeProcessHandle process, uint flags, char* name, ref uint length);
}
