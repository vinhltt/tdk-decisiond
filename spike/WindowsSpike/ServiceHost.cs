using System.ComponentModel;
using System.IO.Pipes;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;

namespace WindowsSpike;

/// <summary>The broker as a Windows service under its virtual account, without a package for services.</summary>
internal static unsafe class ServiceHost
{
    public const string Name = "tdkd-broker";
    public const string Account = @"NT SERVICE\tdkd-broker";

    private const uint OwnProcess = 0x10;
    private const uint Running = 4;
    private const uint Stopped = 1;
    private const uint StopPending = 3;
    private const uint AcceptStopAndShutdown = 5;

    private static readonly ManualResetEventSlim StopRequested = new();
    private static Arguments s_arguments = null!;
    private static Report s_report = null!;
    private static nint s_status;

    public static string Root => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "tdkd");

    /// <summary>Asks the service manager, which no standard user can lie to.</summary>
    public static string ProcessIdOf(string name)
    {
        const uint connect = 1;
        const uint queryStatus = 4;
        var manager = Native.OpenSCManagerW(null, null, connect);
        if (manager == 0)
        {
            return $"OpenSCManager: {Native.Outcome(false)}";
        }

        var service = Native.OpenServiceW(manager, name, queryStatus);
        try
        {
            if (service == 0)
            {
                return $"OpenService: {Native.Outcome(false)}";
            }

            return Native.QueryServiceStatusEx(service, 0, out var status, (uint)sizeof(Native.ServiceStatusProcess), out _) != 0
                ? $"{status.ProcessId} (state {status.Status.State})"
                : Native.Outcome(false);
        }
        finally
        {
            _ = Native.CloseServiceHandle(manager);
            if (service != 0)
            {
                _ = Native.CloseServiceHandle(service);
            }
        }
    }

    public static int Install(Arguments arguments, Report report)
    {
        const uint all = 0xF003F;
        const uint serviceAll = 0xF01FF;
        const uint manual = 3;
        const uint normalErrors = 1;
        const uint sidInformation = 5;
        const uint requiredPrivileges = 6;

        var manager = Native.OpenSCManagerW(null, null, all);
        Protection.Check(manager == 0 ? 0 : 1);
        var service = Native.CreateServiceW(
            manager, Name, "tdkd broker", serviceAll, OwnProcess, manual, normalErrors,
            $"\"{Environment.ProcessPath}\" service --out {arguments.Require("service-out")} --truth {arguments.Require("truth")}",
            null, 0, null, Account, null);
        Protection.Check(service == 0 ? 0 : 1);
        report.Try("install.service-sid", () =>
        {
            uint unrestricted = 1;
            return Native.Outcome(Native.ChangeServiceConfig2W(service, sidInformation, &unrestricted) != 0);
        });
        report.Try("install.only-one-privilege", () =>
        {
            fixed (char* list = "SeChangeNotifyPrivilege\0\0")
            {
                var pointer = (nint)list;
                return Native.Outcome(Native.ChangeServiceConfig2W(service, requiredPrivileges, &pointer) != 0);
            }
        });
        report.Add("install.sid-from-name", Protection.ServiceSid(Name));
        report.Try("install.sid-from-system", () => new NTAccount(Account).Translate(typeof(SecurityIdentifier)));
        _ = Native.CloseServiceHandle(service);
        _ = Native.CloseServiceHandle(manager);

        report.Try("install.data-folder", () =>
        {
            CreateDataFolder(Root);
            return new DirectoryInfo(Root).GetAccessControl().GetSecurityDescriptorSddlForm(AccessControlSections.Owner | AccessControlSections.Access);
        });
        return 0;
    }

    /// <summary>System, administrators and the service; nothing is inherited from the parent folder.</summary>
    public static void CreateDataFolder(string path)
    {
        var security = new DirectorySecurity();
        security.SetOwner(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null));
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        (SecurityIdentifier Account, FileSystemRights Rights)[] entries =
        [
            (new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl),
            (new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), FileSystemRights.FullControl),
            (Protection.ServiceSid(Name), FileSystemRights.Modify),
        ];
        foreach (var (account, rights) in entries)
        {
            security.AddAccessRule(new FileSystemAccessRule(
                account, rights, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None,
                AccessControlType.Allow));
        }

        new DirectoryInfo(path).Create(security);
    }

    /// <summary>What a given user may do with the service itself.</summary>
    public static int Rights(Arguments arguments, Report report)
    {
        (string Name, uint Right)[] rights =
            [("QUERY_STATUS", 4), ("QUERY_CONFIG", 1), ("CHANGE_CONFIG", 2), ("START", 0x10), ("STOP", 0x20), ("WRITE_DAC", 0x40000)];
        foreach (var (name, right) in rights)
        {
            report.Try($"service.{name}", () =>
            {
                var manager = Native.OpenSCManagerW(null, null, 1);
                var service = Native.OpenServiceW(manager, Name, right);
                var outcome = Native.Outcome(service != 0);
                _ = Native.CloseServiceHandle(manager);
                if (service != 0)
                {
                    _ = Native.CloseServiceHandle(service);
                }

                return outcome;
            });
        }

        return 0;
    }

    public static int Run(Arguments arguments, Report report)
    {
        s_arguments = arguments;
        s_report = report;
        fixed (char* name = Name)
        {
            var table = stackalloc Native.ServiceTableEntry[2];
            table[0] = new Native.ServiceTableEntry { Name = name, Main = &ServiceMain };
            table[1] = default;
            if (Native.StartServiceCtrlDispatcherW(table) == 0)
            {
                report.Add("service.dispatcher", Native.Outcome(false));
                return 1;
            }
        }

        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void ServiceMain(uint count, char** values)
    {
        s_status = Native.RegisterServiceCtrlHandlerExW(Name, &Handle, 0);
        try
        {
            s_report.Add("service.start", DateTimeOffset.Now);
            Protection.Describe(s_report);
            s_report.Add("service.variables", string.Join(' ', Environment.GetEnvironmentVariables().Keys.Cast<string>().Order()));
            s_report.Add("service.diagnostics-pipe", Libraries.HasDiagnosticsPipe());
            var sentinel = Sentinel.Create();
            File.WriteAllBytes(s_arguments.Require("truth"), sentinel);
            Memory.Keep(sentinel);
            Vaulting.OpenAsService(s_report);

            var server = Pipes.Build(
                Name, Pipes.SecurityFor(PipeAccessRights.ReadWrite, refuseNetwork: true), s_report, $"service {Environment.ProcessId}", null);
            s_report.Try("service.pipe", () =>
            {
                server.StartAsync().GetAwaiter().GetResult();
                return "ok";
            });
            SetState(Running);
            StopRequested.Wait();
            server.StopAsync().GetAwaiter().GetResult();
            Memory.KeepAlive();
        }
        catch (Exception exception)
        {
            s_report.Add("service.failure", $"{exception.GetType().Name}: {exception.Message}");
        }

        SetState(Stopped);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static uint Handle(uint control, uint eventType, nint eventData, nint context)
    {
        const uint stop = 1;
        const uint shutdown = 5;
        if (control is stop or shutdown)
        {
            SetState(StopPending);
            StopRequested.Set();
        }

        return 0;
    }

    private static void SetState(uint state)
    {
        var status = new Native.ServiceStatus
        {
            Type = OwnProcess,
            State = state,
            Accepted = state == Running ? AcceptStopAndShutdown : 0,
            WaitHint = state == StopPending ? 10_000u : 0,
        };
        _ = Native.SetServiceStatus(s_status, &status);
    }
}
