using System.ComponentModel;
using System.Runtime.Versioning;
using System.Security.Principal;
using Tdkd.Broker.Commands;
using Tdkd.Broker.Update;
using Tdkd.Contracts;
using Tdkd.Contracts.Configuration;

namespace Tdkd.Broker.Platform.Windows;

/// <summary>Sets the broker up as a service of Windows with an account of its own.</summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsServiceManager : IServiceManager
{
    private readonly ServiceFiles _files = new(ServicePaths.For(OsFamily.Windows));

    /// <summary>
    /// Where the install script puts the programs for the whole computer. Asked from Windows, because a variable is only what
    /// the caller says.
    /// </summary>
    public static string ProgramFolder { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "tdkd");

    /// <summary>The step before the service: whoever has the programs only for one user does not have them where it needs them.</summary>
    public static string InstallPrograms =>
        $"Install the programs into {ProgramFolder} first: run the install script with '-System' in a PowerShell that was started "
        + "with \"Run as administrator\".";

    public static bool HasPrograms => File.Exists(Path.Combine(ProgramFolder, "tdkd-broker.exe"));

    public ServicePaths Paths => _files.Paths;

    public string LogCommand => ServiceEventLog.ReadCommand;

    public string RestartCommand => ServicePaths.RestartCommandFor(OsFamily.Windows);

    public bool IsAdministrator => Environment.IsPrivilegedProcess;

    public bool HasVault => File.Exists(_files.VaultFile);

    public ServiceState ReadState()
    {
        try
        {
            return InstalledService.Read() is not { } service
                ? ServiceState.NotInstalled
                : new ServiceState
                {
                    IsInstalled = true,
                    IsRunning = service.IsRunning,
                    HasFailed = service.HasFailed,
                    StartsWithSystem = service.StartsWithSystem,
                    Identity = File.Exists(_files.IdentityFile) ? IdentityProtection.Encrypted : IdentityProtection.None,
                    Users = [.. ReadAllowedUsers().Select(account => WindowsAccounts.NameOf(account) ?? account.Value)],
                };
        }
        catch (Win32Exception exception)
        {
            throw Refused("to show the service", exception);
        }
    }

    /// <summary>
    /// Every command here runs with the rights of an administrator. A program that other programs of the user can replace must
    /// not get them, so such a program refuses, and says where the right one comes from instead of asking for more rights.
    /// </summary>
    public void RequireTrustedProgram(string program)
    {
        if (!string.Equals(Path.GetDirectoryName(program), ProgramFolder, StringComparison.OrdinalIgnoreCase))
        {
            throw new CommandException(
                $"Do not run {program} as administrator, because other programs of yours may be able to replace it. "
                + $"{InstallPrograms} Then run the command there with '{ServicePlatform.AdministratorCommand("<command>")}'.");
        }

        WriteAccess.RequireAdministratorsOnly(program);
    }

    public void Install(string program, IReadOnlyList<string> users)
    {
        RequireTrustedProgram(program);
        try
        {
            // Names that do not exist are found out before anything changes.
            var named = users.Count > 0 ? FindUsers(users) : null;
            _files.Prepare();
            _files.WriteAllowedUsers(AllowedUsers.Format(named ?? ChooseUsers()));
            ServiceEventLog.Register();
            InstalledService.Install(program, startsWithSystem: HasVault);
        }
        catch (Win32Exception exception)
        {
            throw Refused("to install the service", exception);
        }

        if (HasVault)
        {
            Restart();
        }
    }

    public void Uninstall(bool keepVault)
    {
        try
        {
            InstalledService.Remove();
        }
        catch (Win32Exception exception)
        {
            throw Refused("to remove the service", exception);
        }

        // Windows keeps the profile it made for the account: its registry part stays loaded after the service is gone, so it cannot
        // be deleted. The broker stores nothing there.
        ServiceEventLog.Unregister();
        _files.Retire(keepVault);
    }

    public void Restart()
    {
        string reason;
        try
        {
            if (InstalledService.Restart())
            {
                return;
            }

            reason = "";
        }
        catch (Win32Exception exception)
        {
            reason = $" ({exception.Message})";
        }

        throw new CommandException(
            $"The broker service did not start{reason}. To see why, run '{LogCommand}'.", ExitCodes.InternalError);
    }

    /// <summary>
    /// Windows lets nobody act as the account of a service. The files get their access list from the folder instead, which lets
    /// the service use what an administrator created there.
    /// </summary>
    public IDisposable ActAsService()
    {
        _files.RequireData();
        return new NewFiles(_files);
    }

    public void StoreIdentity(ReadOnlySpan<byte> identity)
    {
        var encrypted = ServiceIdentity.Wrap(identity);
        using (ActAsService())
        {
            _files.WriteIdentity(encrypted);
        }

        try
        {
            // From now on there is something to serve.
            InstalledService.StartWithSystem();
        }
        catch (Win32Exception exception)
        {
            throw Refused("to start the service with the system", exception);
        }
    }

    public byte[] ReadIdentity() => ServiceIdentity.Read(_files.IdentityFile);

    private List<SecurityIdentifier> ReadAllowedUsers()
    {
        try
        {
            return
            [
                .. AllowedUsers.Parse(File.ReadAllText(_files.AllowedUsersFile)).Order()
                    .Select(account => new SecurityIdentifier(account)),
            ];
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or FormatException or ArgumentException)
        {
            // The service refuses to start with such a list and says so. Here it means that nobody is allowed.
            return [];
        }
    }

    private static List<(string Account, string Name)> FindUsers(IReadOnlyList<string> names) =>
    [
        .. names.Select(name => WindowsAccounts.FindUser(name)
                ?? throw new CommandException("This computer knows no user of a name given with --user."))
            .Distinct()
            .Select(Describe),
    ];

    private List<(string Account, string Name)> ChooseUsers()
    {
        if (ReadAllowedUsers() is { Count: > 0 } present)
        {
            return [.. present.Select(Describe)];
        }

        // The system itself needs no access, and a list that names it would hide a mistake.
        var user = WindowsAccounts.OfSession();
        return !user.IsWellKnown(WellKnownSidType.LocalSystemSid)
            ? [Describe(user)]
            : throw new CommandException(
                "It is not known who may use the service, because no user started this command. Name each of them with "
                + "--user <name>.");
    }

    private static (string Account, string Name) Describe(SecurityIdentifier account) =>
        (account.Value, WindowsAccounts.NameOf(account) ?? "unknown");

    private static CommandException Refused(string step, Win32Exception exception) =>
        new($"Windows refused {step}: {exception.Message}", ExitCodes.InternalError);

    private sealed class NewFiles(ServiceFiles files) : IDisposable
    {
        public void Dispose() => files.GiveNewFilesToAdministrators();
    }
}
