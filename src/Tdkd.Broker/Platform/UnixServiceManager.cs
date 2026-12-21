using System.Runtime.Versioning;
using Tdkd.Broker.Commands;
using Tdkd.Broker.Platform.MacOS;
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

    private const UnixFileMode OwnerOnlyFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private const UnixFileMode OwnerOnly = OwnerOnlyFile | UnixFileMode.UserExecute;
    private const UnixFileMode PublicFile =
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead;

    protected const UnixFileMode PublicDirectory =
        PublicFile | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;

    private readonly ServiceFolders _folders = new(paths);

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
                + (IsInstalledProgram(program)
                    ? WriteAccess.Remedy("root") + " Then install again with the install script and '--system', because somebody may have "
                        + "replaced the program."
                    : $"Install the programs for the whole system with the install script and '--system', and run 'sudo {InstalledProgram}'."),
                ExitCodes.UnsafeEnvironment);
        }
    }

    public abstract ServiceState ReadState();

    public void Install(string program, IReadOnlyList<string> users)
    {
        // Everything that can refuse comes first, because the message then says that nothing was changed.
        RequireServiceSupport();
        RequireSafeProgram(program);
        var present = FindServiceAccount();
        _folders.RequireTrusted(present?.UserId);
        if (File.Exists(DataFile(ServiceIdentitySource.PlainFile)))
        {
            // Closing it without a word would hide that the keys in the vault may be known.
            _folders.RequireClosed(present?.UserId);
        }

        var allowed = ChooseUsers(users);
        var account = present ?? CreateServiceAccount();
        CreatePublicDirectory(Paths.SettingsDirectory);
        WritePublicFile(AllowedUsersFile, AllowedUsers.Format(allowed));
        TakeOverData(account);

        InstallService(InstalledProgram, account);
    }

    public void Uninstall(bool keepVault)
    {
        // Everything below these folders is deleted or changes hands, so they have to be the ones of the service.
        _folders.RequirePlaces();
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

    /// <exception cref="CommandException">The vault or what opens it may come from somebody else, or others can read it.</exception>
    public IDisposable ActAsService()
    {
        var account = FindServiceAccount() ?? throw new CommandException(
            $"The account {BrokerAddress.ServiceAccount} is missing. Run "
            + $"'{ServicePlatform.AdministratorCommand("service install")}' to create it again.");
        _folders.RequireUsable(account.UserId);
        return UnixIdentity.ActAs(account);
    }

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

    /// <summary>
    /// Adds to the state of the service what its files say: who may use it, and whether others can read what opens the vault. This
    /// account may not be allowed to see either, and the rest of the state holds all the same.
    /// </summary>
    protected ServiceState Examine(ServiceState state)
    {
        var accounts = AllowedUsers.Read(AllowedUsersFile, out var problem);
        return _folders.Examine(
            state with
            {
                // Somebody who was deleted has only a number.
                Users = [.. accounts.Select(account => FindByAccount(account)?.Name ?? account)],
                UsersNotRead = problem,
            },
            FindServiceAccount()?.UserId);
    }

    protected static CommandException IdentityIsMissing() => new(
        $"The identity that opens the vault of the service is missing. {StartOver}", ExitCodes.InternalError);

    protected CommandException DidNotStart() => new(
        $"The broker service did not start. To see why, run '{LogCommand}'.", ExitCodes.InternalError);

    /// <summary>A folder that everybody can look into. It passes on no access list to what is created in it.</summary>
    protected static void CreatePublicDirectory(string path)
    {
        Directory.CreateDirectory(path, PublicDirectory);
        RemoveAccessLists(path);
        File.SetUnixFileMode(path, PublicDirectory);
    }

    protected static void WritePublicFile(string path, byte[] content)
    {
        PrivateFile.Replace(path, content);
        File.SetUnixFileMode(path, PublicFile);
    }

    /// <summary>
    /// The service runs the program as it is at every start, so nobody else may be able to replace it, nor a link on the way to it.
    /// </summary>
    private void RequireSafeProgram(string program)
    {
        if (!IsInstalledProgram(program))
        {
            throw new CommandException(
                $"The service runs the program in {ServicePlatform.ProgramFolder}, where only an administrator can change it, but "
                + $"this one is {program}. Install the programs for the whole system first: run the install script with "
                + $"'--system'. Then run 'sudo {InstalledProgram} service install'.");
        }

        RequireTrustedProgram(InstalledProgram);
    }

    /// <summary>A program learns its own path without links, and some systems have /usr/local somewhere else.</summary>
    private static bool IsInstalledProgram(string program) =>
        program == InstalledProgram
        || (UnixFile.IdentityOf(program) is { } file && file == UnixFile.IdentityOf(InstalledProgram));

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

        if (AllowedUsers.Read(AllowedUsersFile, out _) is { Count: > 0 } present)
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

    /// <summary>
    /// Creates the data folder, or gives to the service what is not its own there: a folder that an earlier uninstall kept, or a
    /// file that an administrator copied back.
    /// </summary>
    private void TakeOverData(UnixAccount account)
    {
        Directory.CreateDirectory(Paths.DataDirectory, OwnerOnly);
        RemoveAccessLists(Paths.DataDirectory);
        if (UnixFile.Read(Paths.DataDirectory).Owner != account.UserId || _folders.FindFilesToTakeOver(account.UserId).Count > 0)
        {
            GiveData(account.UserId, account.GroupId);
        }

        File.SetUnixFileMode(Paths.DataDirectory, OwnerOnly);
    }

    /// <summary>
    /// Gives the data folder and everything in it to an account. Root keeps the folder until the end, so that nobody can exchange
    /// a file in it after it was examined.
    /// </summary>
    private void GiveData(uint user, uint group)
    {
        UnixIdentity.GiveTo(Paths.DataDirectory, UnixIdentity.Root, UnixIdentity.Root);
        File.SetUnixFileMode(Paths.DataDirectory, OwnerOnly);
        foreach (var path in Directory.EnumerateFileSystemEntries(Paths.DataDirectory))
        {
            if (user != UnixIdentity.Root && _folders.FindProblem(path, user) is { } problem)
            {
                throw new CommandException(
                    $"{problem} It was not there a moment ago, so something changes the files of the service. The service has no access "
                    + "to them now.",
                    ExitCodes.UnsafeEnvironment);
            }

            // What the service put there can be a link or a second name of a file of the system, which keeps its rights.
            if (UnixFile.FindEntry(path) is { IsLink: false, IsDirectory: false, Names: 1 })
            {
                RemoveAccessLists(path);
                File.SetUnixFileMode(path, OwnerOnlyFile);
            }

            UnixIdentity.GiveTo(path, user, group);
        }

        UnixIdentity.GiveTo(Paths.DataDirectory, user, group);
    }

    /// <summary>On Linux the mode alone closes a file, because it limits what a list can allow.</summary>
    private static void RemoveAccessLists(string path)
    {
        if (OperatingSystem.IsMacOS())
        {
            MacAccessList.Remove(path);
        }
    }

    private static void DeleteDirectory(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
    }
}
