using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Tdkd.Broker.Platform.Windows;

/// <summary>A handle of the service manager of Windows, or of one service.</summary>
[SupportedOSPlatform("windows")]
internal sealed class ServiceHandle() : SafeHandleZeroOrMinusOneIsInvalid(ownsHandle: true)
{
    protected override bool ReleaseHandle() => ServiceCalls.CloseServiceHandle(handle) != 0;
}

/// <summary>The calls to the service manager of Windows. A result of zero, or an invalid handle, means failure.</summary>
[SupportedOSPlatform("windows")]
internal static unsafe partial class ServiceCalls
{
    public static void Require(int result)
    {
        if (result == 0)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
    }

    /// <summary>SERVICE_STATUS</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Status
    {
        public uint Type;
        public uint State;
        public uint AcceptedControls;
        public uint ExitCode;
        public uint ExitCodeOfService;
        public uint CheckPoint;
        public uint WaitHint;
    }

    /// <summary>SERVICE_STATUS_PROCESS</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct ProcessStatus
    {
        public Status Status;
        public uint ProcessId;
        public uint Flags;
    }

    /// <summary>QUERY_SERVICE_CONFIGW; the texts follow in the same buffer.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Configuration
    {
        public uint Type;
        public uint Start;
        public uint ErrorControl;
        public char* CommandLine;
        public char* LoadOrderGroup;
        public uint Tag;
        public char* Dependencies;
        public char* Account;
        public char* DisplayName;
    }

    /// <summary>SERVICE_FAILURE_ACTIONSW</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct FailureActions
    {
        public uint ResetSeconds;
        public char* RebootMessage;
        public char* Command;
        public uint Count;
        public FailureAction* Actions;
    }

    /// <summary>SC_ACTION</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct FailureAction
    {
        public int Kind;
        public uint DelayMilliseconds;
    }

    /// <summary>SERVICE_TABLE_ENTRYW</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct TableEntry
    {
        public char* Name;
        public delegate* unmanaged[Stdcall]<uint, char**, void> Main;
    }

    [LibraryImport("advapi32", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial ServiceHandle OpenSCManagerW(string? machine, string? database, uint access);

    [LibraryImport("advapi32", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial ServiceHandle OpenServiceW(ServiceHandle manager, string name, uint access);

    [LibraryImport("advapi32", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial ServiceHandle CreateServiceW(
        ServiceHandle manager, string name, string displayName, uint access, uint type, uint start, uint errorControl,
        string commandLine, string? loadOrderGroup, uint* tag, string? dependencies, string account, string? password);

    [LibraryImport("advapi32", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial int ChangeServiceConfigW(
        ServiceHandle service, uint type, uint start, uint errorControl, string? commandLine, string? loadOrderGroup, uint* tag,
        string? dependencies, string? account, string? password, string? displayName);

    [LibraryImport("advapi32", SetLastError = true)]
    public static partial int ChangeServiceConfig2W(ServiceHandle service, uint kind, void* information);

    [LibraryImport("advapi32", SetLastError = true)]
    public static partial int QueryServiceConfigW(ServiceHandle service, Configuration* buffer, uint size, out uint needed);

    [LibraryImport("advapi32", SetLastError = true)]
    public static partial int QueryServiceStatusEx(
        ServiceHandle service, int kind, out ProcessStatus status, uint size, out uint needed);

    [LibraryImport("advapi32", SetLastError = true)]
    public static partial int SetServiceObjectSecurity(ServiceHandle service, uint information, byte* descriptor);

    [LibraryImport("advapi32", SetLastError = true)]
    public static partial int StartServiceW(ServiceHandle service, uint count, char** arguments);

    [LibraryImport("advapi32", SetLastError = true)]
    public static partial int ControlService(ServiceHandle service, uint control, out Status status);

    [LibraryImport("advapi32", SetLastError = true)]
    public static partial int DeleteService(ServiceHandle service);

    [LibraryImport("advapi32", SetLastError = true)]
    public static partial int CloseServiceHandle(nint handle);

    /// <summary>For the process of the service: returns when the service has stopped.</summary>
    [LibraryImport("advapi32", SetLastError = true)]
    public static partial int StartServiceCtrlDispatcherW(TableEntry* table);

    /// <summary>Returns a handle that needs not be closed.</summary>
    [LibraryImport("advapi32", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial nint RegisterServiceCtrlHandlerExW(
        string name, delegate* unmanaged[Stdcall]<uint, uint, nint, nint, uint> handler, nint context);

    [LibraryImport("advapi32", SetLastError = true)]
    public static partial int SetServiceStatus(nint handle, Status* status);
}
