using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace WindowsSpike;

/// <summary>The Win32 calls of the experiments. BOOL results stay integers: zero means failure.</summary>
internal static unsafe partial class Native
{
    public const uint ProcessTerminate = 0x1;
    public const uint ProcessCreateThread = 0x2;
    public const uint ProcessVmOperation = 0x8;
    public const uint ProcessVmRead = 0x10;
    public const uint ProcessVmWrite = 0x20;
    public const uint ProcessDupHandle = 0x40;
    public const uint ProcessQueryInformation = 0x400;
    public const uint ProcessQueryLimitedInformation = 0x1000;
    public const uint ReadControl = 0x20000;
    public const uint WriteDac = 0x40000;
    public const uint WriteOwner = 0x80000;
    public const uint Synchronize = 0x100000;
    public const uint ProcessAllAccess = 0x1FFFFF;

    public const uint ThreadGetContext = 0x8;
    public const uint ThreadSetContext = 0x10;
    public const uint ThreadAllAccess = 0x1FFFFF;

    public const int OwnerInformation = 1;
    public const int DaclInformation = 4;

    public const uint CreateSuspended = 0x4;
    public const uint DetachedProcess = 0x8;
    public const uint CreateNewConsole = 0x10;
    public const uint CreateUnicodeEnvironment = 0x400;
    public const uint ExtendedStartupInfo = 0x80000;
    public const uint CreateNoWindow = 0x8000000;

    public const nint HandleListAttribute = 0x00020002;
    public const nint MitigationAttribute = 0x00020007;
    public const nint PseudoConsoleAttribute = 0x00020016;

    public const uint GenericRead = 0x80000000;
    public const uint GenericWrite = 0x40000000;

    [StructLayout(LayoutKind.Sequential)]
    public struct StartupInfo
    {
        public uint Size;
        public char* Reserved;
        public char* Desktop;
        public char* Title;
        public uint X, Y, Width, Height, Columns, Rows, Fill, Flags;
        public ushort ShowWindow, Reserved2Size;
        public byte* Reserved2;
        public nint StandardInput, StandardOutput, StandardError;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct StartupInfoEx
    {
        public StartupInfo Info;
        public nint Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ProcessInformation
    {
        public nint Process, Thread;
        public uint ProcessId, ThreadId;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct SecurityAttributes
    {
        public uint Length;
        public byte* Descriptor;
        public int Inherit;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MemoryRegion
    {
        public nuint Base, AllocationBase;
        public uint AllocationProtect;
        public ushort Partition;
        public nuint Size;
        public uint State, Protect, Type;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DataBlob
    {
        public uint Size;
        public byte* Data;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ServiceStatus
    {
        public uint Type, State, Accepted, ExitCode, SpecificExitCode, CheckPoint, WaitHint;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ServiceStatusProcess
    {
        public ServiceStatus Status;
        public uint ProcessId, Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ServiceTableEntry
    {
        public char* Name;
        public delegate* unmanaged[Stdcall]<uint, char**, void> Main;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct TokenPrivilege
    {
        public uint Count;
        public long Luid;
        public uint Attributes;
    }

    // Processes, threads and memory.
    [LibraryImport("kernel32", SetLastError = true)]
    public static partial nint OpenProcess(uint access, int inherit, uint processId);

    [LibraryImport("kernel32", SetLastError = true)]
    public static partial nint OpenThread(uint access, int inherit, uint threadId);

    [LibraryImport("kernel32")]
    public static partial nint GetCurrentProcess();

    [LibraryImport("kernel32")]
    public static partial nint GetCurrentThread();

    [LibraryImport("kernel32", SetLastError = true)]
    public static partial int CloseHandle(nint handle);

    [LibraryImport("kernel32", SetLastError = true)]
    public static partial int GetHandleInformation(nint handle, out uint flags);

    [LibraryImport("kernel32", SetLastError = true)]
    public static partial int SetHandleInformation(nint handle, uint mask, uint flags);

    [LibraryImport("kernel32", SetLastError = true)]
    public static partial int DuplicateHandle(
        nint sourceProcess, nint source, nint targetProcess, out nint target, uint access, int inherit, uint options);

    [LibraryImport("kernel32", SetLastError = true)]
    public static partial nuint VirtualQueryEx(nint process, nuint address, out MemoryRegion region, nuint length);

    [LibraryImport("kernel32", SetLastError = true)]
    public static partial int ReadProcessMemory(nint process, nuint address, byte* buffer, nuint size, out nuint read);

    [LibraryImport("dbghelp", SetLastError = true)]
    public static partial int MiniDumpWriteDump(
        nint process, uint processId, SafeFileHandle file, uint type, nint exception, nint stream, nint callback);

    [LibraryImport("kernel32", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial int CreateProcessW(
        string? application, char* commandLine, SecurityAttributes* process, SecurityAttributes* thread, int inheritHandles,
        uint flags, char* environment, string? directory, StartupInfoEx* startup, out ProcessInformation information);

    [LibraryImport("kernel32", SetLastError = true)]
    public static partial int InitializeProcThreadAttributeList(byte* list, uint count, uint flags, ref nuint size);

    [LibraryImport("kernel32", SetLastError = true)]
    public static partial int UpdateProcThreadAttribute(
        byte* list, uint flags, nint attribute, void* value, nuint size, nint previous, nint returnSize);

    [LibraryImport("kernel32", SetLastError = true)]
    public static partial uint ResumeThread(nint thread);

    [LibraryImport("kernel32", SetLastError = true)]
    public static partial uint WaitForSingleObject(nint handle, uint milliseconds);

    [LibraryImport("kernel32", SetLastError = true)]
    public static partial int GetExitCodeProcess(nint process, out uint code);

    [LibraryImport("kernel32", SetLastError = true)]
    public static partial int SetDefaultDllDirectories(uint flags);

    [LibraryImport("kernel32", SetLastError = true)]
    public static partial int SetProcessMitigationPolicy(int policy, void* buffer, nuint length);

    /// <summary>What a process without a launcher of its own, such as a service, can ask for itself.</summary>
    public static string PreferSystemImages()
    {
        const int imageLoadPolicy = 10;
        var flags = 1u | 2u | 4u; // no remote images, no low label images, prefer System32
        return Outcome(SetProcessMitigationPolicy(imageLoadPolicy, &flags, sizeof(uint)) != 0);
    }

    [LibraryImport("user32")]
    public static partial int EnumWindows(delegate* unmanaged<nint, nint, int> visit, nint parameter);

    [LibraryImport("user32")]
    public static partial uint GetWindowThreadProcessId(nint window, out uint processId);

    [LibraryImport("user32")]
    public static partial int IsWindowVisible(nint window);

    [LibraryImport("user32")]
    public static partial int GetWindowTextW(nint window, char* text, int length);

    [LibraryImport("user32")]
    public static partial int PostMessageW(nint window, uint message, nint first, nint second);

    [LibraryImport("kernel32")]
    public static partial uint SetErrorMode(uint mode);

    [LibraryImport("kernel32")]
    public static partial int WerSetFlags(uint flags);

    // Pipes and consoles.
    [LibraryImport("kernel32", SetLastError = true)]
    public static partial int CreatePipe(out nint read, out nint write, SecurityAttributes* attributes, uint size);

    [LibraryImport("kernel32", SetLastError = true)]
    public static partial int GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint processId);

    [LibraryImport("kernel32", SetLastError = true)]
    public static partial int GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint processId);

    [LibraryImport("kernel32", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial nint CreateFileW(
        string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [LibraryImport("kernel32", SetLastError = true)]
    public static partial int GetConsoleMode(nint console, out uint mode);

    [LibraryImport("kernel32", SetLastError = true)]
    public static partial int SetConsoleMode(nint console, uint mode);

    [LibraryImport("kernel32", SetLastError = true)]
    public static partial int ReadConsoleW(nint console, char* buffer, uint count, out uint read, nint control);

    [LibraryImport("kernel32", SetLastError = true)]
    public static partial int WriteConsoleW(nint console, char* buffer, uint count, out uint written, nint reserved);

    [LibraryImport("kernel32", SetLastError = true)]
    public static partial int FreeConsole();

    [LibraryImport("kernel32", SetLastError = true)]
    public static partial nint GetStdHandle(int which);

    [LibraryImport("kernel32", SetLastError = true)]
    public static partial int SetStdHandle(int which, nint handle);

    [LibraryImport("kernel32")]
    public static partial nint GetConsoleWindow();

    [LibraryImport("kernel32")]
    public static partial int CreatePseudoConsole(uint size, nint input, nint output, uint flags, out nint console);

    [LibraryImport("kernel32")]
    public static partial void ClosePseudoConsole(nint console);

    // Tokens and security descriptors.
    [LibraryImport("advapi32", SetLastError = true)]
    public static partial int OpenProcessToken(nint process, uint access, out nint token);

    [LibraryImport("advapi32", SetLastError = true)]
    public static partial int SetTokenInformation(nint token, int kind, void* information, uint length);

    [LibraryImport("advapi32", SetLastError = true)]
    public static partial int SetKernelObjectSecurity(nint handle, int information, byte* descriptor);

    [LibraryImport("advapi32", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial int LookupPrivilegeValueW(string? system, string name, out long luid);

    [LibraryImport("advapi32", SetLastError = true)]
    public static partial int AdjustTokenPrivileges(
        nint token, int disableAll, TokenPrivilege* state, uint length, nint previous, nint previousLength);

    // Services.
    [LibraryImport("advapi32", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial nint OpenSCManagerW(string? machine, string? database, uint access);

    [LibraryImport("advapi32", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial nint CreateServiceW(
        nint manager, string name, string displayName, uint access, uint type, uint start, uint errorControl, string path,
        string? group, nint tag, string? dependencies, string account, string? password);

    [LibraryImport("advapi32", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial nint OpenServiceW(nint manager, string name, uint access);

    [LibraryImport("advapi32", SetLastError = true)]
    public static partial int CloseServiceHandle(nint handle);

    [LibraryImport("advapi32", SetLastError = true)]
    public static partial int ChangeServiceConfig2W(nint service, uint kind, void* information);

    [LibraryImport("advapi32", SetLastError = true)]
    public static partial int QueryServiceStatusEx(
        nint service, uint kind, out ServiceStatusProcess status, uint size, out uint needed);

    [LibraryImport("advapi32", SetLastError = true)]
    public static partial int StartServiceCtrlDispatcherW(ServiceTableEntry* table);

    [LibraryImport("advapi32", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial nint RegisterServiceCtrlHandlerExW(
        string name, delegate* unmanaged[Stdcall]<uint, uint, nint, nint, uint> handler, nint context);

    [LibraryImport("advapi32", SetLastError = true)]
    public static partial int SetServiceStatus(nint handle, ServiceStatus* status);

    // Data protection.
    [LibraryImport("crypt32", SetLastError = true)]
    public static partial int CryptProtectData(
        DataBlob* input, nint description, nint entropy, nint reserved, nint prompt, uint flags, DataBlob* output);

    [LibraryImport("crypt32", SetLastError = true)]
    public static partial int CryptUnprotectData(
        DataBlob* input, nint description, nint entropy, nint reserved, nint prompt, uint flags, DataBlob* output);

    [LibraryImport("kernel32")]
    public static partial nint LocalFree(nint memory);

    /// <summary>Describes the result of a call that returned <paramref name="result"/>.</summary>
    public static string Outcome(bool succeeded) =>
        succeeded ? "ok" : Failure(Marshal.GetLastPInvokeError());

    public static string Failure(int error) => $"error {error & 0xFFFF} ({Marshal.GetPInvokeErrorMessage(error & 0xFFFF)})";
}
