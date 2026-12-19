using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Tdkd.Broker.Commands;
using Tdkd.Contracts;
using Tdkd.Contracts.Configuration;
using Tdkd.Contracts.Protocol;
using Tdkd.Vault;
using Tdkd.Vault.Storage;

namespace Tdkd.Broker.Platform.Windows;

/// <summary>The files of the service and who may use them.</summary>
/// <remarks>
/// Every user may create a folder next to these, and so also one with their name before the service is installed. The user who
/// did that stays its owner, and an owner may always let anybody in. So nothing is taken over that belongs to somebody who is
/// no administrator.
/// </remarks>
[SupportedOSPlatform("windows")]
internal sealed class ServiceFiles(ServicePaths paths)
{
    /// <summary>The identity that opens the vault, encrypted by <see cref="MachineEncryption"/>.</summary>
    public const string IdentityFileName = "identity.dpapi";

    /// <summary>
    /// Administrators own the folders and may do everything in them, as the system may. The entry for the owner (OW) takes away
    /// the right of an owner to change this list: without it, a file that an administrator created could be opened by every
    /// other program of that person, also by one without administrator rights.
    /// </summary>
    private const string ForAdministrators = "O:BAG:BAD:PAI(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;RC;;;OW)";

    /// <summary>Other users may read what is in the folder.</summary>
    private const string ForEveryoneToRead = $"{ForAdministrators}(A;OICI;0x1200a9;;;BU)";

    private static readonly SecurityIdentifier Administrators = new(WellKnownSidType.BuiltinAdministratorsSid, null);
    private static readonly SecurityIdentifier LocalSystem = new(WellKnownSidType.LocalSystemSid, null);
    private static readonly SecurityIdentifier Users = new(WellKnownSidType.BuiltinUsersSid, null);

    public static SecurityIdentifier Service { get; } = BrokerPipe.AccountOfService(InstalledService.Name);

    /// <summary>
    /// The service changes its files, and replaces them as a whole. For that Windows asks for the right to set their access
    /// list (0x40000), because a file keeps the list of the one whose place it takes.
    /// </summary>
    private static string ForService { get; } = $"{ForAdministrators}(A;OICI;0x1701bf;;;{Service})";

    public ServicePaths Paths { get; } = paths;

    public string AllowedUsersFile { get; } = Path.Combine(paths.SettingsDirectory, AllowedUsers.FileName);

    public string IdentityFile { get; } = Path.Combine(paths.DataDirectory, IdentityFileName);

    public string VaultFile { get; } = Path.Combine(paths.DataDirectory, VaultStore.FileName);

    /// <summary>Creates the folders, or closes existing ones to everybody but administrators and the service.</summary>
    /// <exception cref="CommandException">Something is there that belongs to somebody else.</exception>
    public void Prepare()
    {
        Secure(Paths.SettingsDirectory, ForEveryoneToRead);
        Secure(Paths.DataDirectory, ForService);
        ResetFiles();
        if (File.Exists(AllowedUsersFile))
        {
            Reset(AllowedUsersFile, Administrators, LocalSystem);
        }

        ShowThatIdentityExists();
    }

    /// <summary>The vault goes into a folder that only the service and administrators can open, or it is not written.</summary>
    /// <exception cref="CommandException">The folder is missing, or it belongs to somebody else.</exception>
    public void RequireData()
    {
        if (!Directory.Exists(Paths.DataDirectory))
        {
            throw new CommandException(
                $"{Paths.DataDirectory} is missing. Run '{ServicePlatform.AdministratorCommand("service install")}' to create it "
                + "again.");
        }

        RequireOwner(new DirectoryInfo(Paths.DataDirectory), Administrators, LocalSystem);
    }

    public void WriteAllowedUsers(byte[] content)
    {
        PrivateFile.Replace(AllowedUsersFile, content);
        GiveToAdministrators(AllowedUsersFile);
    }

    /// <param name="encrypted">The result of <see cref="MachineEncryption"/>.</param>
    public void WriteIdentity(byte[] encrypted)
    {
        PrivateFile.Replace(IdentityFile, encrypted);
        ShowThatIdentityExists();
    }

    /// <summary>
    /// Gives the files that this process created to the group of administrators. Windows may be set up to make the user the
    /// owner, and then the next installation would not trust them.
    /// </summary>
    public void GiveNewFilesToAdministrators()
    {
        var self = BrokerPipe.OwnAccount;
        foreach (var file in Directory.EnumerateFiles(Paths.DataDirectory))
        {
            if (OwnerOf(new FileInfo(file)) == self)
            {
                GiveToAdministrators(file);
            }
        }
    }

    /// <summary>Removes the settings, and the data or the access of the service to them.</summary>
    /// <exception cref="CommandException">The folder belongs to somebody else.</exception>
    public void Retire(bool keepData)
    {
        if (!Directory.Exists(Paths.SettingsDirectory))
        {
            return;
        }

        RequireOwner(new DirectoryInfo(Paths.SettingsDirectory), Administrators, LocalSystem);
        File.Delete(AllowedUsersFile);
        if (!keepData)
        {
            Directory.Delete(Paths.SettingsDirectory, recursive: true);
        }
        else if (Directory.Exists(Paths.DataDirectory))
        {
            Secure(Paths.DataDirectory, ForAdministrators);
            ResetFiles();
        }
    }

    private static void Secure(string path, string access)
    {
        var security = new DirectorySecurity();
        security.SetSecurityDescriptorSddlForm(
            access, AccessControlSections.Owner | AccessControlSections.Group | AccessControlSections.Access);

        // A new folder is closed from the first moment. One that exists already is not changed by this, so it is set again.
        var folder = new DirectoryInfo(path);
        folder.Create(security);
        RequireOwner(folder, Administrators, LocalSystem);
        folder.SetAccessControl(security);
    }

    private void ResetFiles()
    {
        foreach (var file in Directory.EnumerateFileSystemEntries(Paths.DataDirectory))
        {
            Reset(file, Administrators, LocalSystem, Service);
        }
    }

    /// <summary>Takes every entry from the access list of a file that does not come from its folder.</summary>
    private static void Reset(string path, params SecurityIdentifier[] owners)
    {
        var file = new FileInfo(path);
        RequireOwner(file, owners);
        var security = new FileSecurity();
        security.SetSecurityDescriptorSddlForm("D:", AccessControlSections.Access);
        file.SetAccessControl(security);
    }

    /// <summary>
    /// Everybody may know whether the service has a vault, and 'service status' tells. The folder itself stays closed, so this
    /// gives other users one right on one file: to ask for its size and date, and nothing else.
    /// </summary>
    private void ShowThatIdentityExists()
    {
        var file = new FileInfo(IdentityFile);
        if (file.Exists)
        {
            var security = file.GetAccessControl(AccessControlSections.Access);
            security.AddAccessRule(new FileSystemAccessRule(Users, FileSystemRights.ReadAttributes, AccessControlType.Allow));
            file.SetAccessControl(security);
        }
    }

    private static void GiveToAdministrators(string path)
    {
        var security = new FileSecurity();
        security.SetOwner(Administrators);
        new FileInfo(path).SetAccessControl(security);
    }

    private static void RequireOwner(FileSystemInfo entry, params SecurityIdentifier[] owners)
    {
        // An administrator who follows a link changes something else than the files of the service.
        entry.Refresh();
        if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            throw new CommandException(
                $"{entry.FullName} only points to another place. Remove it and run the command again.", ExitCodes.UnsafeEnvironment);
        }

        if (OwnerOf(entry) is not { } owner || !owners.Contains(owner))
        {
            throw new CommandException(
                $"{entry.FullName} belongs to another account, so what it holds cannot be trusted. Move it away and run the command "
                + "again.",
                ExitCodes.UnsafeEnvironment);
        }
    }

    private static SecurityIdentifier? OwnerOf(FileSystemInfo entry)
    {
        FileSystemSecurity security = entry.Attributes.HasFlag(FileAttributes.Directory)
            ? new DirectoryInfo(entry.FullName).GetAccessControl(AccessControlSections.Owner)
            : new FileInfo(entry.FullName).GetAccessControl(AccessControlSections.Owner);
        return (SecurityIdentifier?)security.GetOwner(typeof(SecurityIdentifier));
    }
}
