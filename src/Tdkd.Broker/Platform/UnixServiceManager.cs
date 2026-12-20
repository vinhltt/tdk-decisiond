using System.Runtime.Versioning;
using Tdkd.Broker.Commands;
using Tdkd.Broker.Update;
using Tdkd.Contracts;
using Tdkd.Contracts.Configuration;
using Tdkd.Contracts.Protocol;
using Tdkd.Vault;
using Tdkd.Vault.Storage;

namespace Tdkd.Broker.Platform;

/// <summary>
/// What setting up the service has in common on Linux and macOS: the account, the folders, the list of users, and the rights
/// to the vault. The systems differ in how they keep accounts and run a service.
/// </summary>
[UnsupportedOSPlatform("windows")]
internal abstract class UnixServiceManager(ServicePaths paths) : IServiceManager
{
    /// <summary>
    /// Set by sudo to the id of the user who called it. It only fills in a default that the command shows afterwards; whoever
    /// can set it for a process of root could as well name the user.
    /// </summary>
    private const string CallerVariable = "SUDO_UID";

    private const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private const UnixFileMode PublicFile =
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead;

    protected const UnixFileMode PublicDirectory =
        PublicFile | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;

    public ServicePaths Paths { get; } = paths;

    public abstract string LogCommand { get; }

    public abstract string RestartCommand { get; }

    public bool IsAdministrator => UnixIdentity.EffectiveUserId == UnixIdentity.Root;

    public bool HasVault => File.Exists(DataFile(VaultStore.FileName));

    protected static string InstalledProgram => Path.Combine(ServicePlatform.ProgramFolder, "tdkd-broker");

    private string AllowedUsersFile => Path.Combine(Paths.SettingsDirectory, AllowedUsers.FileName);

    /// <summary>What to do when nothing can open the vault any more.</summary>
    protected static string StartOver =>
        $"The vault cannot be opened without it. To start over, run '{ServicePlatform.AdministratorCommand("service uninstall")}', "
        + "let it delete the vault, install the service again and store your keys again.";

    /// <summary>
    /// A program that others can replace may already be another one than was installed. The check helps while nobody has done
    /// so, and keeps people from getting used to such a place.
    /// </summary>
    public void RequireTrustedProgram(string program)
    {
        if (WriteAccess.FindChangeableByOthersThanRoot(program) is { } changeable)
        {
            throw new CommandException(
                $"Do not run {program} as root: users other than root can change {changeable}, so they could replace the program. "
                + "Nothing was changed. "
                + (program == InstalledProgram
                    ? WriteAccess.Remedy("root")
                    : $"Install the programs for the whole system with the install script and '--system', and run 'sudo {InstalledProgram}'."),
                ExitCodes.UnsafeEnvironment);
        }
    }

    public abstract ServiceState ReadState();

    public void Install(string program, IReadOnlyList<string> users)
    {
        RequireServiceSupport();
        RequireSafeProgram(program);
        var allowed = ChooseUsers(users);
        var account = FindServiceAccount() ?? CreateServiceAccount();

        Directory.CreateDirectory(Paths.SettingsDirectory);
        File.SetUnixFileMode(Paths.SettingsDirectory, PublicDirectory);
        WritePublicFile(AllowedUsersFile, AllowedUsers.Format(allowed));
        TakeOverData(account);

        InstallService(program, account);
    }

    public void Uninstall(bool keepVault)
    {
        RemoveService();
        DeleteDirectory(Paths.RuntimeDirectory);
        if (keepVault)
        {
            // The number of the removed account may be given to somebody else, who must not get the vault with it.
            GiveData(UnixIdentity.Root, UnixIdentity.Root);
        }
        else
        {
            DeleteDirectory(Paths.DataDirectory);
        }

        // On macOS the vault is in a folder below the settings.
        if (keepVault && Paths.DataDirectory.StartsWith($"{Paths.SettingsDirectory}/", StringComparison.Ordinal))
        {
            File.Delete(AllowedUsersFile);
        }
        else
        {
            DeleteDirectory(Paths.SettingsDirectory);
        }

        if (FindServiceAccount() is not null)
        {
            DeleteServiceAccount();
        }
    }

    public abstract void Restart();

    public IDisposable ActAsService() => UnixIdentity.ActAs(
        FindServiceAccount() ?? throw new CommandException(
            $"The account {BrokerAddress.ServiceAccount} is missing. Run "
            + $"'{ServicePlatform.AdministratorCommand("service install")}' to create it again."));

    public abstract void StoreIdentity(ReadOnlySpan<byte> identity);

    public abstract byte[] ReadIdentity();

    protected string DataFile(string name) => Path.Combine(Paths.DataDirectory, name);

    /// <exception cref="CommandException">This system has no service manager that could run the broker.</exception>
    protected abstract void RequireServiceSupport();

    protected abstract UnixAccount? FindServiceAccount();

    protected abstract UnixAccount CreateServiceAccount();

    protected abstract void DeleteServiceAccount();

    /// <summary>Finds any user of this machine, also one that only a directory service knows.</summary>
    protected abstract UnixAccount? FindUser(string name);

    /// <inheritdoc cref="FindUser(string)"/>
    protected abstract UnixAccount? FindUser(uint userId);

    /// <summary>Hands the service to the service manager, and starts it when it has a vault.</summary>
    /// <param name="account">The account of the service, to which the data folder belongs already.</param>
    protected abstract void InstallService(string program, UnixAccount account);

    /// <summary>Stops the service and takes it away from the service manager. Does nothing when there is none.</summary>
    protected abstract void RemoveService();

    /// <summary>The users on the list by name, or by number when they have no name any more.</summary>
    protected IReadOnlyList<string> AllowedNames() =>
        [.. ReadAllowedUsers().Select(account => FindByAccount(account)?.Name ?? account)];

    protected static CommandException IdentityIsMissing() => new(
        $"The identity that opens the vault of the service is missing. {StartOver}", ExitCodes.InternalError);

    protected CommandException DidNotStart() => new(
        $"The broker service did not start. To see why, run '{LogCommand}'.", ExitCodes.InternalError);

    protected static void WritePublicFile(string path, byte[] content)
    {
        PrivateFile.Replace(path, content);
        File.SetUnixFileMode(path, PublicFile);
    }

    private IReadOnlyCollection<string> ReadAllowedUsers()
    {
        try
        {
            return [.. AllowedUsers.Parse(File.ReadAllText(AllowedUsersFile)).Order()];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or FormatException)
        {
            // The service refuses to start with such a list and says so. Here it means that nobody is allowed.
            return [];
        }
    }

    /// <summary>The service runs the program as it is at every start, so nobody else may be able to replace it.</summary>
    private void RequireSafeProgram(string program)
    {
        if (program != InstalledProgram)
        {
            throw new CommandException(
                $"The service runs the program in {ServicePlatform.ProgramFolder}, where only an administrator can change it, but "
                + $"this one is {program}. Install the programs for the whole system first: run the install script with "
                + $"'--system'. Then run 'sudo {InstalledProgram} service install'.");
        }

        RequireTrustedProgram(program);
    }

    private List<(string Account, string Name)> ChooseUsers(IReadOnlyList<string> names)
    {
        if (names.Count > 0)
        {
            return
            [
                .. names.Select(name => FindUser(name)
                        ?? throw new CommandException("This machine has no user of a name given with --user."))
                    .DistinctBy(user => user.UserId)
                    .Select(user => (user.Account, user.Name)),
            ];
        }

        if (ReadAllowedUsers() is { Count: > 0 } present)
        {
            return [.. present.Select(account => (account, FindByAccount(account)?.Name ?? "unknown"))];
        }

        // Root itself gets no access by default: it needs none, and a list that names it would hide a mistake.
        return uint.TryParse(Environment.GetEnvironmentVariable(CallerVariable), out var caller)
            && caller != UnixIdentity.Root
            && FindUser(caller) is { } user
                ? [(user.Account, user.Name)]
                : throw new CommandException(
                    "It is not known who may use the service, because this command was not started with sudo by a user. Name "
                    + "each of them with --user <name>.");
    }

    private UnixAccount? FindByAccount(string account) => uint.TryParse(account, out var id) ? FindUser(id) : null;

    /// <summary>Creates the data folder, or gives one that an earlier uninstall kept to the new account.</summary>
    private void TakeOverData(UnixAccount account)
    {
        Directory.CreateDirectory(Paths.DataDirectory, OwnerOnly);
        var owner = UnixFile.Read(Paths.DataDirectory).Owner;
        if (owner == account.UserId)
        {
            return;
        }

        if (owner != UnixIdentity.Root)
        {
            throw new CommandException(
                $"{Paths.DataDirectory} belongs to another account, so what it holds cannot be trusted. Move it away and run "
                + "the command again.",
                ExitCodes.UnsafeEnvironment);
        }

        GiveData(account.UserId, account.GroupId);
    }

    /// <summary>The folder itself goes last, so that its new owner cannot move anything while the files change hands.</summary>
    private void GiveData(uint user, uint group)
    {
        foreach (var entry in Directory.EnumerateFileSystemEntries(Paths.DataDirectory))
        {
            UnixIdentity.GiveTo(entry, user, group);
        }

        File.SetUnixFileMode(Paths.DataDirectory, OwnerOnly);
        UnixIdentity.GiveTo(Paths.DataDirectory, user, group);
    }

    private static void DeleteDirectory(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
    }
}
