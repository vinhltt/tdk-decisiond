using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using Tdkd.Broker.Commands;
using Tdkd.Contracts;
using Tdkd.Contracts.Protocol;

namespace Tdkd.Broker.Platform.Windows;

/// <param name="HasFailed">It is stopped, and its last run did not end in order.</param>
internal sealed record InstalledServiceState(bool IsRunning, bool HasFailed, bool StartsWithSystem);

/// <summary>The broker service as the service manager of Windows knows it: what it runs, as whom, and who may change it.</summary>
[SupportedOSPlatform("windows")]
internal static unsafe class InstalledService
{
    public const string Name = BrokerAddress.WindowsServiceName;

    private const string DisplayName = "tdkd broker";
    private const string Description = "Keeps provider keys and adds them to the requests of tdkd.";

    /// <summary>Windows creates this account with the service. Nobody can log on with it.</summary>
    private const string Account = $@"NT SERVICE\{Name}";

    /// <summary>
    /// Administrators and the system may do everything. Everybody else on this computer may only ask for the configuration
    /// (CC) and the state (LC), also in a session without a desktop, which the list that Windows sets would leave out.
    /// </summary>
    private const string AccessRights =
        "D:(A;;CCDCLCSWRPWPDTLOCRSDRCWDWO;;;SY)(A;;CCDCLCSWRPWPDTLOCRSDRCWDWO;;;BA)(A;;CCLCRC;;;AU)";

    private const uint Connect = 0x1; // SC_MANAGER_CONNECT
    private const uint CreateServices = 0x2; // SC_MANAGER_CREATE_SERVICE

    private const uint QueryConfiguration = 0x1;
    private const uint ChangeConfiguration = 0x2;
    private const uint QueryStatus = 0x4;
    private const uint Start = 0x10;
    private const uint Stop = 0x20;
    private const uint Delete = 0x10000;
    private const uint Everything = 0xF01FF; // SERVICE_ALL_ACCESS

    private const uint OwnProcess = 0x10; // SERVICE_WIN32_OWN_PROCESS
    private const uint Unchanged = uint.MaxValue; // SERVICE_NO_CHANGE
    private const uint WithSystem = 2; // SERVICE_AUTO_START
    private const uint OnDemand = 3; // SERVICE_DEMAND_START
    private const uint NormalErrors = 1; // SERVICE_ERROR_NORMAL

    private const uint Stopped = 1;
    private const uint StartPending = 2;
    private const uint StopPending = 3;
    private const uint Running = 4;

    private const uint NeverStarted = 1077; // ERROR_SERVICE_NEVER_STARTED
    private const int AlreadyRunning = 1056; // ERROR_SERVICE_ALREADY_RUNNING
    private const int NotInstalled = 1060; // ERROR_SERVICE_DOES_NOT_EXIST
    private const int AcceptsNoControl = 1061; // ERROR_SERVICE_CANNOT_ACCEPT_CTRL
    private const int NotActive = 1062; // ERROR_SERVICE_NOT_ACTIVE
    private const int MarkedForDeletion = 1072; // ERROR_SERVICE_MARKED_FOR_DELETE
    private const int AlreadyExists = 1073; // ERROR_SERVICE_EXISTS

    /// <summary>The service gets 30 seconds to connect to the service manager, and a few to load the vault.</summary>
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

    private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(50);

    /// <summary>Needs no rights. Returns null when there is no such service.</summary>
    public static InstalledServiceState? Read()
    {
        using var service = TryOpen(QueryConfiguration | QueryStatus);
        if (service is null)
        {
            return null;
        }

        const int largest = 8192; // the documented limit
        var buffer = stackalloc nint[largest / sizeof(nint)];
        var configuration = (ServiceCalls.Configuration*)buffer;
        ServiceCalls.Require(ServiceCalls.QueryServiceConfigW(service, configuration, largest, out _));
        var status = Query(service);
        return new InstalledServiceState(
            status.State == Running,
            status is { State: Stopped, ExitCode: not (0 or NeverStarted) },
            configuration->Start == WithSystem);
    }

    /// <summary>Creates the service, or gives an existing one the same settings.</summary>
    /// <param name="startsWithSystem">False while there is nothing to serve.</param>
    /// <exception cref="Win32Exception">Windows refused a step.</exception>
    public static void Install(string program, bool startsWithSystem)
    {
        // Without the quotation marks, Windows would also try "C:\Program.exe".
        var commandLine = $"\"{program}\" service run";
        var start = startsWithSystem ? WithSystem : OnDemand;
        using var manager = OpenManager(Connect | CreateServices);
        using var created = ServiceCalls.CreateServiceW(
            manager, Name, DisplayName, Everything, OwnProcess, start, NormalErrors, commandLine, null, null, null, Account, null);
        if (!created.IsInvalid)
        {
            Configure(created);
            return;
        }

        var error = Marshal.GetLastPInvokeError();
        if (error == MarkedForDeletion)
        {
            throw new CommandException(
                "Windows has not finished removing the previous service, because a program still looks at it. Close the Services "
                + "window and the Task Manager, then run the command again.",
                ExitCodes.InternalError);
        }

        if (error != AlreadyExists)
        {
            throw new Win32Exception(error);
        }

        using var service = Open(Everything);
        ServiceCalls.Require(ServiceCalls.ChangeServiceConfigW(
            service, OwnProcess, start, NormalErrors, commandLine, null, null, null, Account, null, DisplayName));
        Configure(service);
    }

    public static void StartWithSystem()
    {
        using var service = Open(ChangeConfiguration);
        ServiceCalls.Require(ServiceCalls.ChangeServiceConfigW(
            service, Unchanged, WithSystem, Unchanged, null, null, null, null, null, null, null));
    }

    /// <summary>Starts the service, or stops it first when it runs, and waits until it serves or has ended.</summary>
    /// <returns>False when it ended.</returns>
    /// <exception cref="Win32Exception">Windows did not start it.</exception>
    public static bool Restart()
    {
        using var service = Open(QueryStatus | Start | Stop);
        StopAndWait(service);

        // The service manager may start it as well, after an earlier failure. What it started has the same settings.
        if (ServiceCalls.StartServiceW(service, 0, null) == 0 && Marshal.GetLastPInvokeError() is not AlreadyRunning and var error)
        {
            throw new Win32Exception(error);
        }

        var waiting = Stopwatch.StartNew();
        uint state;
        while ((state = Query(service).State) == StartPending && waiting.Elapsed < Limit)
        {
            Thread.Sleep(Pause);
        }

        return state == Running;
    }

    /// <summary>Does nothing when there is no such service.</summary>
    /// <exception cref="Win32Exception">Windows refused a step.</exception>
    public static void Remove()
    {
        using (var service = TryOpen(QueryStatus | Stop | Delete))
        {
            if (service is null)
            {
                return;
            }

            // Before it stops: a restart that was planned after a failure cannot be canceled, and nothing starts a service
            // that is marked like this.
            if (ServiceCalls.DeleteService(service) == 0 && Marshal.GetLastPInvokeError() is not MarkedForDeletion and var error)
            {
                throw new Win32Exception(error);
            }

            StopAndWait(service);
        }

        // It is gone once nobody else has it open either. Installing it again says so when that takes longer.
        var waiting = Stopwatch.StartNew();
        while (waiting.Elapsed < TimeSpan.FromSeconds(5))
        {
            using var left = TryOpen(QueryStatus);
            if (left is null)
            {
                return;
            }

            left.Dispose();
            Thread.Sleep(Pause);
        }
    }

    private static void StopAndWait(ServiceHandle service)
    {
        const uint stop = 1; // SERVICE_CONTROL_STOP
        var waiting = Stopwatch.StartNew();
        while (Query(service).State is not Stopped and var state)
        {
            // It accepts this once it runs. Until then, and while it stops already, there is nothing to do but wait.
            if (state == Running
                && ServiceCalls.ControlService(service, stop, out _) == 0
                && Marshal.GetLastPInvokeError() is not (AcceptsNoControl or NotActive) and var error)
            {
                throw new Win32Exception(error);
            }

            if (waiting.Elapsed > Limit)
            {
                throw new CommandException("The broker service did not stop in time.", ExitCodes.InternalError);
            }

            Thread.Sleep(Pause);
        }
    }

    /// <summary>Everything that the call to create a service has no parameter for.</summary>
    private static void Configure(ServiceHandle service)
    {
        const uint accessList = 0x4; // DACL_SECURITY_INFORMATION
        var descriptor = new RawSecurityDescriptor(AccessRights);
        var security = new byte[descriptor.BinaryLength];
        descriptor.GetBinaryForm(security, 0);
        fixed (byte* pointer = security)
        {
            ServiceCalls.Require(ServiceCalls.SetServiceObjectSecurity(service, accessList, pointer));
        }

        fixed (char* description = Description)
        {
            var text = description;
            ServiceCalls.Require(ServiceCalls.ChangeServiceConfig2W(service, 1, &text)); // SERVICE_CONFIG_DESCRIPTION
        }

        // Files and pipes can name the service itself.
        uint ownIdentifier = 1; // SERVICE_SID_TYPE_UNRESTRICTED
        ServiceCalls.Require(ServiceCalls.ChangeServiceConfig2W(service, 5, &ownIdentifier)); // SERVICE_CONFIG_SERVICE_SID_INFO

        // Windows takes every other right from the process when it starts. Services normally keep the one to act as a client.
        fixed (char* privileges = "SeChangeNotifyPrivilege\0")
        {
            var list = privileges; // ends with an empty text
            ServiceCalls.Require(ServiceCalls.ChangeServiceConfig2W(service, 6, &list)); // SERVICE_CONFIG_REQUIRED_PRIVILEGES_INFO
        }

        SetRestarts(service);
    }

    /// <summary>
    /// Starts it again four times within five minutes and then leaves it alone. The reason may go away by itself, such as a
    /// program that had taken the name of the pipe.
    /// </summary>
    private static void SetRestarts(ServiceHandle service)
    {
        const int restart = 1; // SC_ACTION_RESTART
        const int count = 5;
        var actions = stackalloc ServiceCalls.FailureAction[count];
        for (var index = 0; index < count - 1; index++)
        {
            actions[index] = new ServiceCalls.FailureAction { Kind = restart, DelayMilliseconds = 5000 };
        }

        // The last one counts for all that follow.
        actions[count - 1] = default;
        var plan = new ServiceCalls.FailureActions { ResetSeconds = 300, Count = count, Actions = actions };
        ServiceCalls.Require(ServiceCalls.ChangeServiceConfig2W(service, 2, &plan)); // SERVICE_CONFIG_FAILURE_ACTIONS

        // Also when it ends with an error instead of crashing.
        var afterErrors = 1;
        ServiceCalls.Require(ServiceCalls.ChangeServiceConfig2W(service, 4, &afterErrors)); // SERVICE_CONFIG_FAILURE_ACTIONS_FLAG
    }

    private static ServiceCalls.Status Query(ServiceHandle service)
    {
        ServiceCalls.Require(ServiceCalls.QueryServiceStatusEx(
            service, 0, out var status, (uint)sizeof(ServiceCalls.ProcessStatus), out _)); // SC_STATUS_PROCESS_INFO
        return status.Status;
    }

    private static ServiceHandle OpenManager(uint access)
    {
        var manager = ServiceCalls.OpenSCManagerW(null, null, access);
        return manager.IsInvalid ? throw LastError(manager) : manager;
    }

    private static ServiceHandle Open(uint access) => TryOpen(access) ?? throw new Win32Exception(NotInstalled);

    private static ServiceHandle? TryOpen(uint access)
    {
        using var manager = OpenManager(Connect);
        var service = ServiceCalls.OpenServiceW(manager, Name, access);
        if (!service.IsInvalid)
        {
            return service;
        }

        var failure = LastError(service);
        return failure.NativeErrorCode == NotInstalled ? null : throw failure;
    }

    private static Win32Exception LastError(ServiceHandle invalid)
    {
        var failure = new Win32Exception(Marshal.GetLastPInvokeError());
        invalid.Dispose();
        return failure;
    }
}
