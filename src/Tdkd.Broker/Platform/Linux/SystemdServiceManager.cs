using System.Runtime.Versioning;
using System.Security.Cryptography;
using Tdkd.Broker.Commands;
using Tdkd.Broker.Hardening;
using Tdkd.Broker.Update;
using Tdkd.Contracts;
using Tdkd.Contracts.Configuration;
using Tdkd.Contracts.Protocol;
using Tdkd.Vault;
using Tdkd.Vault.Storage;

namespace Tdkd.Broker.Platform.Linux;

/// <summary>Sets the broker up as a systemd service with an account of its own.</summary>
[SupportedOSPlatform("linux")]
internal sealed class SystemdServiceManager : IServiceManager
{
    /// <summary>Where the install script puts the programs for the whole system.</summary>
    private const string ProgramFolder = "/usr/local/bin";

    /// <summary>Exists when systemd runs the system, and not merely when it is installed.</summary>
    private const string SystemdMarker = "/run/systemd/system";

    /// <summary>
    /// Set by sudo to the id of the user who called it. It only fills in a default that the command shows afterwards; whoever
    /// can set it for a process of root could as well name the user.
    /// </summary>
    private const string CallerVariable = "SUDO_UID";

    private const string Systemctl = "systemctl";
    private const string SystemdCreds = "systemd-creds";

    private const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private const UnixFileMode PublicFile =
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead;
    private const UnixFileMode PublicDirectory =
        PublicFile | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;

    /// <summary>Longer than the unit gives the service to stop and start again.</summary>
    private static readonly TimeSpan RestartLimit = TimeSpan.FromSeconds(75);

    public ServicePaths Paths { get; } = ServicePaths.For(OsFamily.Linux);

    public string LogCommand => $"sudo journalctl --unit {SystemdUnit.Name} --lines 20";

    public string RestartCommand => $"sudo systemctl restart {SystemdUnit.Name}";

    public bool IsAdministrator => LinuxProcess.EffectiveUserId == LinuxIdentity.Root;

    public bool HasVault => File.Exists(DataFile(VaultStore.FileName));

    private string AllowedUsersFile => Path.Combine(Paths.SettingsDirectory, AllowedUsers.FileName);

    public ServiceState ReadState()
    {
        string unit;
        try
        {
            unit = File.ReadAllText(SystemdUnit.FilePath);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return ServiceState.NotInstalled;
        }

        var properties = ReadProperties();
        var state = properties.GetValueOrDefault("ActiveState");
        return new ServiceState
        {
            IsInstalled = true,
            IsRunning = state == "active",
            HasFailed = state == "failed" || properties.GetValueOrDefault("SubState") == "auto-restart",
            StartsWithSystem = properties.GetValueOrDefault("UnitFileState") == "enabled",
            Identity = SystemdUnit.IdentityOf(unit),
            Users = [.. ReadAllowedUsers().Select(account => FindByAccount(account)?.Name ?? account)],
        };
    }

    public void Install(string program, IReadOnlyList<string> users)
    {
        if (!Directory.Exists(SystemdMarker))
        {
            throw new CommandException(
                "systemd does not run this system, and the broker service needs it. Use 'tdkd-broker unlock' instead.");
        }

        RequireSafeProgram(program);
        var allowed = ChooseUsers(users);
        var account = FindServiceAccount() ?? CreateServiceAccount();
        TakeOverData(account);

        Directory.CreateDirectory(Paths.SettingsDirectory);
        File.SetUnixFileMode(Paths.SettingsDirectory, PublicDirectory);
        WritePublicFile(AllowedUsersFile, AllowedUsers.Format(allowed));

        WriteUnit(program);
        SystemProgram.Require(Systemctl, "enable", SystemdUnit.Name);
        if (HasVault)
        {
            Restart();
        }
    }

    public void Uninstall(bool keepVault)
    {
        if (File.Exists(SystemdUnit.FilePath))
        {
            var stopped = SystemProgram.Run(
                Systemctl, ["disable", "--now", SystemdUnit.Name], timeout: RestartLimit);
            if (!stopped.Succeeded)
            {
                throw SystemProgram.Failed(Systemctl, ["disable", "--now", SystemdUnit.Name], stopped);
            }

            File.Delete(SystemdUnit.FilePath);
            SystemProgram.Require(Systemctl, "daemon-reload");

            // Fails when there is nothing to forget.
            SystemProgram.Run(Systemctl, ["reset-failed", SystemdUnit.Name]);
        }

        DeleteDirectory(Paths.RuntimeDirectory);
        DeleteDirectory(Paths.SettingsDirectory);
        if (keepVault)
        {
            // The number of the removed account may be given to somebody else, who must not get the vault with it.
            GiveData(LinuxIdentity.Root, LinuxIdentity.Root);
        }
        else
        {
            DeleteDirectory(Paths.DataDirectory);
        }

        if (FindServiceAccount() is not null)
        {
            SystemProgram.Require("userdel", BrokerAddress.ServiceAccount);
        }
    }

    public void Restart()
    {
        // systemd does not start a service again that failed too often, unless it is told to forget that.
        SystemProgram.Run(Systemctl, ["reset-failed", SystemdUnit.Name]);
        var restarted = SystemProgram.Run(Systemctl, ["restart", SystemdUnit.Name], timeout: RestartLimit);

        // A unit whose condition is not met counts as a success, although nothing runs.
        if (!restarted.Succeeded || ReadProperties().GetValueOrDefault("ActiveState") != "active")
        {
            throw new CommandException(
                $"The broker service did not start. To see why, run '{LogCommand}'.", ExitCodes.InternalError);
        }
    }

    public IDisposable ActAsService() => LinuxIdentity.ActAs(
        FindServiceAccount() ?? throw new CommandException(
            $"The account {BrokerAddress.ServiceAccount} is missing. Run "
            + $"'{ServicePlatform.AdministratorCommand("service install")}' to create it again."));

    public void StoreIdentity(ReadOnlySpan<byte> identity)
    {
        var encrypted = TryEncrypt(identity);
        var (kept, outdated) = encrypted is null
            ? (SystemdUnit.PlainIdentityFile, SystemdUnit.EncryptedIdentityFile)
            : (SystemdUnit.EncryptedIdentityFile, SystemdUnit.PlainIdentityFile);
        using (ActAsService())
        {
            PrivateFile.Replace(DataFile(kept), encrypted ?? identity);
            File.Delete(DataFile(outdated));
        }

        // The unit says where the identity is.
        WriteUnit(Path.Combine(ProgramFolder, "tdkd-broker"));
    }

    public byte[] ReadIdentity()
    {
        byte[] encrypted;
        using (ActAsService())
        {
            if (File.Exists(DataFile(SystemdUnit.PlainIdentityFile)))
            {
                return SecretFile.Read(DataFile(SystemdUnit.PlainIdentityFile));
            }

            if (!File.Exists(DataFile(SystemdUnit.EncryptedIdentityFile)))
            {
                throw new CommandException(
                    $"The identity that opens the vault of the service is missing. {StartOver}", ExitCodes.InternalError);
            }

            encrypted = File.ReadAllBytes(DataFile(SystemdUnit.EncryptedIdentityFile));
        }

        var opened = Decrypt(encrypted);
        if (opened.Succeeded && opened.Output.Length > 0)
        {
            return opened.Output;
        }

        SecretBytes.Zero(opened.Output);
        throw new CommandException(
            "This machine cannot decrypt the identity that opens the vault of the service, for example because its security "
            + $"chip was reset or the disk came from another machine ({opened.Error}). {StartOver}",
            ExitCodes.InternalError);
    }

    private static string StartOver =>
        $"The vault cannot be opened without it. To start over, run '{ServicePlatform.AdministratorCommand("service uninstall")}', "
        + "let it delete the vault, install the service again and store your keys again.";

    private string DataFile(string name) => Path.Combine(Paths.DataDirectory, name);

    /// <summary>
    /// Encrypts the identity with the security chip of the machine, when there is one, and a key of this installation, so
    /// that a copy of the files in the data folder does not open the vault.
    /// </summary>
    /// <returns>
    /// Null when this machine cannot do it: systemd is older than version 250, or finds no key to use. The result was
    /// decrypted once as a check, because one that does not open would lose the vault.
    /// </returns>
    private static byte[]? TryEncrypt(ReadOnlySpan<byte> identity)
    {
        if (SystemProgram.Find(SystemdCreds) is null)
        {
            return null;
        }

        // Bound to the security chip itself and to no measurement of the system. Some versions would otherwise bind it to the
        // state of Secure Boot, and the next firmware update would lose the vault.
        var encrypted = SystemProgram.Run(
            SystemdCreds, ["encrypt", $"--name={SystemdUnit.CredentialName}", "--tpm2-pcrs=", "-", "-"], identity);
        if (!encrypted.Succeeded || encrypted.Output.Length == 0)
        {
            return null;
        }

        var opened = Decrypt(encrypted.Output);
        try
        {
            return opened.Succeeded && CryptographicOperations.FixedTimeEquals(opened.Output, identity) ? encrypted.Output : null;
        }
        finally
        {
            SecretBytes.Zero(opened.Output);
        }
    }

    /// <returns>The output holds the identity, and the caller zeroes it.</returns>
    private static SystemProgramResult Decrypt(ReadOnlySpan<byte> encrypted) => SystemProgram.Run(
        SystemdCreds, ["decrypt", $"--name={SystemdUnit.CredentialName}", "--newline=no", "-", "-"], encrypted);

    private static Dictionary<string, string> ReadProperties()
    {
        if (!Directory.Exists(SystemdMarker))
        {
            return [];
        }

        // Anybody may ask, and the answer holds nothing but these states.
        var shown = SystemProgram.Run(
            Systemctl, ["show", SystemdUnit.Name, "--property=ActiveState,SubState,UnitFileState"]);
        return System.Text.Encoding.UTF8.GetString(shown.Output)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split('=', 2))
            .Where(parts => parts.Length == 2)
            .ToDictionary(parts => parts[0], parts => parts[1]);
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
    private static void RequireSafeProgram(string program)
    {
        if (Path.GetDirectoryName(program) != ProgramFolder)
        {
            throw new CommandException(
                $"The service runs the program in {ProgramFolder}, where only an administrator can change it, but this one is "
                + $"{program}. Install the programs for the whole system first: run the install script with '--system'. Then "
                + $"run 'sudo {ProgramFolder}/tdkd-broker service install'.");
        }

        for (var path = program; path is not null; path = Path.GetDirectoryName(path))
        {
            WriteAccess.RequireExclusive(path);
        }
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
            && caller != LinuxIdentity.Root
            && FindUser(caller) is { } user
                ? [(user.Account, user.Name)]
                : throw new CommandException(
                    "It is not known who may use the service, because this command was not started with sudo by a user. Name "
                    + "each of them with --user <name>.");
    }

    private static LinuxAccount? FindServiceAccount() => LinuxAccounts.Read().Find(BrokerAddress.ServiceAccount);

    private static LinuxAccount? FindUser(string name) =>
        LinuxAccounts.Read().Find(name) ?? AskDirectory(name)?.Find(name);

    private static LinuxAccount? FindByAccount(string account) =>
        uint.TryParse(account, out var id) ? FindUser(id) : null;

    private static LinuxAccount? FindUser(uint id) => LinuxAccounts.Read().Find(id) ?? AskDirectory($"{id}")?.Find(id);

    /// <summary>Users of a company network are not in the file of this machine, but this program of the system knows them.</summary>
    private static LinuxAccounts? AskDirectory(string user)
    {
        if (SystemProgram.Find("getent") is null)
        {
            return null;
        }

        var found = SystemProgram.Run("getent", ["passwd", "--", user]);
        return found.Succeeded ? new LinuxAccounts(System.Text.Encoding.UTF8.GetString(found.Output)) : null;
    }

    private static LinuxAccount CreateServiceAccount()
    {
        SystemProgram.Require(
            "useradd", "--system", "--user-group", "--no-create-home", "--home-dir", "/nonexistent",
            "--shell", SystemProgram.Find("nologin") ?? "/bin/false", "--comment", "tdkd broker service",
            BrokerAddress.ServiceAccount);
        return FindServiceAccount() ?? throw new CommandException(
            $"The account {BrokerAddress.ServiceAccount} was created but cannot be found.", ExitCodes.InternalError);
    }

    /// <summary>Creates the data folder, or gives one that an earlier uninstall kept to the new account.</summary>
    private void TakeOverData(LinuxAccount account)
    {
        Directory.CreateDirectory(Paths.DataDirectory, OwnerOnly);
        var owner = UnixFile.Read(Paths.DataDirectory).Owner;
        if (owner == account.UserId)
        {
            return;
        }

        if (owner != LinuxIdentity.Root)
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
            LinuxIdentity.GiveTo(entry, user, group);
        }

        File.SetUnixFileMode(Paths.DataDirectory, OwnerOnly);
        LinuxIdentity.GiveTo(Paths.DataDirectory, user, group);
    }

    private void WriteUnit(string program)
    {
        var identity = File.Exists(DataFile(SystemdUnit.PlainIdentityFile)) ? IdentityProtection.FilePermissions
            : File.Exists(DataFile(SystemdUnit.EncryptedIdentityFile)) ? IdentityProtection.Encrypted
            : IdentityProtection.None;
        WritePublicFile(
            SystemdUnit.FilePath, System.Text.Encoding.UTF8.GetBytes(SystemdUnit.Render(program, Paths, identity)));
        SystemProgram.Require(Systemctl, "daemon-reload");
    }

    private static void WritePublicFile(string path, byte[] content)
    {
        PrivateFile.Replace(path, content);
        File.SetUnixFileMode(path, PublicFile);
    }

    private static void DeleteDirectory(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
    }
}
