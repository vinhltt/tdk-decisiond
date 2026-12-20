using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Tdkd.Contracts;

namespace Tdkd.Broker.Platform.Windows;

/// <summary>Connects the process of the service to the service manager of Windows, which starts and stops it.</summary>
/// <remarks>
/// Windows calls functions of this class, and it calls them without an object, so what they share is static. A process has one
/// service.
/// </remarks>
[SupportedOSPlatform("windows")]
internal static unsafe class WindowsServiceHost
{
    private const uint Stopped = 1;
    private const uint StartPending = 2;
    private const uint StopPending = 3;
    private const uint Running = 4;

    private static readonly Lock Gate = new();
    private static Func<TextWriter, int>? s_command;
    private static Action? s_stop;
    private static nint s_manager;
    private static uint s_state;
    private static int s_exitCode;

    /// <summary>True once the service manager has started the service in this process. Nobody else can do that.</summary>
    public static bool IsConnected => s_manager != 0;

    /// <summary>
    /// These words and nothing else. Any other way to write the command gets no connection to the service manager, and it then
    /// refuses to run.
    /// </summary>
    public static bool IsStartedBy(IReadOnlyList<string> arguments) => arguments is ["service", "run"];

    /// <param name="command">Runs the service until it ends. Gets a place for its error messages and returns an exit code.</param>
    /// <returns>The exit code of the command, or an error when the service manager did not start this process.</returns>
    public static int Run(Func<TextWriter, int> command)
    {
        const int notStartedByManager = 1063; // ERROR_FAILED_SERVICE_CONTROLLER_CONNECT
        s_command = command;
        fixed (char* name = InstalledService.Name)
        {
            var services = stackalloc ServiceCalls.TableEntry[2];
            services[0] = new ServiceCalls.TableEntry { Name = name, Main = &RunService };
            services[1] = default;

            // Returns when the service has stopped. Windows calls the function above on a thread of its own.
            if (ServiceCalls.StartServiceCtrlDispatcherW(services) == 0)
            {
                var error = Marshal.GetLastPInvokeError();
                Console.Error.WriteLine(error == notStartedByManager
                    ? "tdkd-broker: Only the service manager of Windows runs this command. To start the service, run "
                        + $"'{ServicePlatform.AdministratorCommand("service install")}'."
                    : $"tdkd-broker: The service manager of Windows cannot be reached: {new Win32Exception(error).Message}");
                return ExitCodes.UnsafeEnvironment;
            }
        }

        return s_exitCode;
    }

    /// <param name="stop">Ends the command in order. Called at most once the service manager asks for it.</param>
    public static void ReportServing(Action stop)
    {
        s_stop = stop;
        Report(Running);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void RunService(uint count, char** arguments)
    {
        s_manager = ServiceCalls.RegisterServiceCtrlHandlerExW(InstalledService.Name, &Handle, 0);
        if (s_manager == 0)
        {
            // Without this nothing can be reported, so the process ends, and the service manager notes that.
            ServiceEventLog.WriteError(
                $"The service cannot be controlled by Windows: {new Win32Exception(Marshal.GetLastPInvokeError()).Message}");
            Environment.Exit(ExitCodes.InternalError);
        }

        Report(StartPending);
        using var errors = new StringWriter();
        s_exitCode = s_command!(errors);
        if (errors.ToString().Trim() is { Length: > 0 } message)
        {
            ServiceEventLog.WriteError(message);
        }

        // Last, because Windows may end the process from here on.
        Report(Stopped);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static uint Handle(uint control, uint eventKind, nint eventData, nint context)
    {
        const uint stop = 1;
        const uint askForState = 4;
        const uint shutdown = 5;
        const uint notImplemented = 120; // ERROR_CALL_NOT_IMPLEMENTED
        switch (control)
        {
            case stop or shutdown:
                Report(StopPending);
                s_stop?.Invoke();
                return 0;
            case askForState:
                return 0;
            default:
                return notImplemented;
        }
    }

    private static void Report(uint state)
    {
        const uint ownProcess = 0x10; // SERVICE_WIN32_OWN_PROCESS
        const uint stopAndShutdown = 0x1 | 0x4; // SERVICE_ACCEPT_STOP, SERVICE_ACCEPT_SHUTDOWN
        const uint ownExitCode = 1066; // ERROR_SERVICE_SPECIFIC_ERROR
        const uint timeToStart = 30_000;

        // An estimate for the service manager, which may take the service for hung after it. Stopping cancels every request at
        // once, and the broker waits BrokerDaemon.DrainTime at most for one that does not end and for the server to close. The
        // rest is a reserve for a slow machine.
        const uint timeToStop = 15_000;
        lock (Gate)
        {
            // The service manager forgets the handle when the service has stopped, and using it again can crash the process.
            if (s_state == Stopped)
            {
                return;
            }

            s_state = state;
            var hasFailed = state == Stopped && s_exitCode != ExitCodes.Success;
            var status = new ServiceCalls.Status
            {
                Type = ownProcess,
                State = state,
                AcceptedControls = state == Running ? stopAndShutdown : 0,
                ExitCode = hasFailed ? ownExitCode : 0,
                ExitCodeOfService = hasFailed ? (uint)s_exitCode : 0,
                WaitHint = state switch { StartPending => timeToStart, StopPending => timeToStop, _ => 0 },
            };

            // There is nobody to tell when this fails. The service manager then sees the process end without a report.
            _ = ServiceCalls.SetServiceStatus(s_manager, &status);
        }
    }
}
