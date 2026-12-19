using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Tdkd.Broker.Hardening.Windows;

/// <summary>The Windows calls that start, protect and inspect the broker process. A result of zero means failure.</summary>
[SupportedOSPlatform("windows")]
internal static unsafe partial class SystemCalls
{
    public const uint Infinite = uint.MaxValue;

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
    public struct SecurityAttributes
    {
        public uint Length;
        public byte* Descriptor;
        public int IsInheritable;
    }

    [LibraryImport("kernel32")]
    public static partial char* GetCommandLineW();

    [LibraryImport("kernel32", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial int CreateProcessW(
        string program, char* commandLine, SecurityAttributes* process, SecurityAttributes* thread, int inheritHandles,
        uint flags, char* environment, string? directory, StartupInfo* startup, out ProcessInformation information);

    [LibraryImport("kernel32", SetLastError = true)]
    public static partial int InitializeProcThreadAttributeList(byte* list, uint count, uint flags, ref nuint size);

    [LibraryImport("kernel32", SetLastError = true)]
    public static partial int UpdateProcThreadAttribute(
        byte* list, uint flags, nint attribute, void* value, nuint size, nint previous, nint returnSize);

    [LibraryImport("kernel32")]
    public static partial void DeleteProcThreadAttributeList(byte* list);

    /// <summary>A handle with every right on this process; it needs not be closed.</summary>
    [LibraryImport("kernel32")]
    public static partial nint GetCurrentProcess();

    [LibraryImport("kernel32")]
    public static partial nint GetCurrentThread();

    [LibraryImport("kernel32", SetLastError = true)]
    public static partial uint ResumeThread(nint thread);

    [LibraryImport("kernel32", SetLastError = true)]
    public static partial int TerminateProcess(nint process, uint exitCode);

    [LibraryImport("kernel32", SetLastError = true)]
    public static partial uint WaitForSingleObject(SafeProcessHandle process, uint milliseconds);

    [LibraryImport("kernel32", SetLastError = true)]
    public static partial int GetExitCodeProcess(SafeProcessHandle process, out uint exitCode);

    [LibraryImport("kernel32", SetLastError = true)]
    public static partial int GetProcessMitigationPolicy(nint process, int policy, out uint flags, nuint size);

    [LibraryImport("kernel32", SetLastError = true)]
    public static partial int SetProcessMitigationPolicy(int policy, in uint flags, nuint size);

    [LibraryImport("kernel32")]
    public static partial uint GetErrorMode();

    [LibraryImport("kernel32")]
    public static partial uint SetErrorMode(uint mode);

    [LibraryImport("kernel32", SetLastError = true)]
    public static partial int DuplicateHandle(
        nint sourceProcess, nint source, nint targetProcess, out SafeProcessHandle target, uint access, int inherit, uint options);

    [LibraryImport("kernel32", SetLastError = true)]
    public static partial int SetHandleInformation(nint handle, uint mask, uint flags);

    [LibraryImport("kernel32", SetLastError = true)]
    public static partial int CloseHandle(nint handle);

    [LibraryImport("kernel32", SetLastError = true)]
    public static partial int CreatePipe(out SafeFileHandle read, out SafeFileHandle write, SecurityAttributes* attributes, uint size);

    [LibraryImport("kernel32")]
    public static partial uint GetFileType(nint file);

    [LibraryImport("kernel32", SetLastError = true)]
    public static partial nint GetStdHandle(int stream);

    [LibraryImport("kernel32", SetLastError = true)]
    public static partial int SetStdHandle(int stream, nint handle);

    [LibraryImport("kernel32", SetLastError = true)]
    public static partial int FreeConsole();

    [LibraryImport("advapi32", SetLastError = true)]
    public static partial int OpenProcessToken(nint process, uint access, out SafeAccessTokenHandle token);

    [LibraryImport("advapi32", SetLastError = true)]
    public static partial int GetTokenInformation(
        SafeAccessTokenHandle token, int kind, byte* information, uint length, out uint needed);

    [LibraryImport("advapi32", SetLastError = true)]
    public static partial int SetTokenInformation(SafeAccessTokenHandle token, int kind, void* information, uint length);

    [LibraryImport("advapi32", SetLastError = true)]
    public static partial int GetKernelObjectSecurity(
        nint handle, int information, byte* descriptor, uint length, out uint needed);

    [LibraryImport("advapi32", SetLastError = true)]
    public static partial int SetKernelObjectSecurity(nint handle, int information, byte* descriptor);
}
