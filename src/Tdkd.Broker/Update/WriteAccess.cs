using System.Globalization;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Tdkd.Broker.Commands;
using Tdkd.Contracts;

namespace Tdkd.Broker.Update;

/// <summary>
/// Finds out whether someone besides this user and the administrators can change a file or folder. A program that others can
/// replace does not stay the one that was checked.
/// </summary>
internal static class WriteAccess
{
    /// <summary>The service of Windows that owns the system folders.</summary>
    private const string TrustedInstaller = "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464";

    /// <summary>Enough to put something else in the place of a folder, or to get such a right.</summary>
    [SupportedOSPlatform("windows")]
    private const FileSystemRights Replacement =
        FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles | FileSystemRights.ChangePermissions
        | FileSystemRights.TakeOwnership | (FileSystemRights)0x10000000; // GENERIC_ALL

    [SupportedOSPlatform("windows")]
    private const FileSystemRights AnyChange =
        Replacement | FileSystemRights.WriteData | FileSystemRights.AppendData | (FileSystemRights)0x40000000; // GENERIC_WRITE

    /// <exception cref="CommandException">Someone else can change the file or folder.</exception>
    public static void RequireExclusive(string path)
    {
        var othersCanWrite = OperatingSystem.IsWindows()
            ? OthersCanWriteWindows(path, CurrentUserAndAdministrators(), AnyChange)
            : OthersCanWrite(UnixFile.Read(path), UnixFile.CurrentUser, ReadLines("/etc/passwd"), ReadLines("/etc/group"));
        if (othersCanWrite)
        {
            throw new CommandException(
                $"Another user can change {path} and could replace a program after it was checked. Nothing was changed. "
                + (OperatingSystem.IsWindows()
                    ? "Remove the write access of other users and try again."
                    : "The folder and the programs must belong to you; 'chmod go-w' takes the write access of others away."),
                ExitCodes.UnsafeEnvironment);
        }
    }

    /// <param name="accounts">Lines of <c>/etc/passwd</c>.</param>
    /// <param name="groups">Lines of <c>/etc/group</c>.</param>
    [UnsupportedOSPlatform("windows")]
    internal static bool OthersCanWrite(UnixFile file, uint user, IReadOnlyList<string> accounts, IReadOnlyList<string> groups)
    {
        if ((file.Owner != 0 && file.Owner != user) || file.Mode.HasFlag(UnixFileMode.OtherWrite))
        {
            return true;
        }

        return file.Mode.HasFlag(UnixFileMode.GroupWrite) && file.Group != 0
            && !IsPrivateGroup(file.Group, user, accounts, groups);
    }

    /// <summary>
    /// Many distributions give every user a group of their own and let it write to new folders. Such a group is fine when
    /// the system files show that nobody else is in it.
    /// </summary>
    private static bool IsPrivateGroup(uint group, uint user, IReadOnlyList<string> accounts, IReadOnlyList<string> groups)
    {
        // name:password:user id:group id:...
        var members = accounts.Select(line => line.Split(':')).Where(fields => fields.Length > 3 && IsId(fields[3], group)).ToList();
        if (members.Count == 0 || members.Any(fields => !IsId(fields[2], user)))
        {
            return false;
        }

        // name:password:group id:member,member
        var names = members.Select(fields => fields[0]).ToHashSet(StringComparer.Ordinal);
        var entries = groups.Select(line => line.Split(':')).Where(fields => fields.Length > 3 && IsId(fields[2], group)).ToList();
        return entries.Count > 0 && entries
            .SelectMany(fields => fields[3].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .All(names.Contains);
    }

    private static bool IsId(string field, uint id) =>
        uint.TryParse(field, NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value == id;

    private static string[] ReadLines(string path)
    {
        try
        {
            return File.ReadAllLines(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Without the file no group counts as private, which is the safe answer.
            return [];
        }
    }

    /// <summary>
    /// For a program that the system starts with more rights than the user has. The user who asks is not trusted here, because
    /// the other programs of that user have the same rights.
    /// </summary>
    /// <exception cref="CommandException">
    /// Someone who is no administrator can change the file or folder, or put something else in its place.
    /// </exception>
    [SupportedOSPlatform("windows")]
    public static void RequireAdministratorsOnly(string path)
    {
        var trusted = Administrators();
        var changeable = OthersCanWriteWindows(path, trusted, AnyChange) ? path : null;

        // New files above it do no harm, and every user may create some in the root of the drive.
        for (var parent = Path.GetDirectoryName(path); changeable is null && parent is not null; parent = Path.GetDirectoryName(parent))
        {
            changeable = OthersCanWriteWindows(parent, trusted, Replacement) ? parent : null;
        }

        if (changeable is not null)
        {
            throw new CommandException(
                $"Users who are no administrators can change {changeable}, so they could replace {path}. Nothing was changed.",
                ExitCodes.UnsafeEnvironment);
        }
    }

    [SupportedOSPlatform("windows")]
    public static bool IsOfAdministrators(string folder) =>
        new DirectoryInfo(folder).GetAccessControl(AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier)) is
            SecurityIdentifier owner && owner.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid);

    /// <summary>
    /// Makes the group of administrators the owner of a file that this process created. Windows takes the person instead, who
    /// keeps the rights of an owner in programs without administrator rights as well.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public static void GiveToAdministrators(string file)
    {
        var security = new FileSecurity();
        security.SetOwner(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null));
        new FileInfo(file).SetAccessControl(security);
    }

    [SupportedOSPlatform("windows")]
    private static SecurityIdentifier[] Administrators() =>
    [
        new(WellKnownSidType.LocalSystemSid, null),
        new(WellKnownSidType.BuiltinAdministratorsSid, null),
        new(TrustedInstaller),
    ];

    [SupportedOSPlatform("windows")]
    private static SecurityIdentifier[] CurrentUserAndAdministrators()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return [identity.User!, .. Administrators()];
    }

    /// <summary>The owner counts as well, because the owner may give every right to anyone.</summary>
    [SupportedOSPlatform("windows")]
    private static bool OthersCanWriteWindows(string path, SecurityIdentifier[] trusted, FileSystemRights changes)
    {
        const AccessControlSections sections = AccessControlSections.Access | AccessControlSections.Owner;
        FileSystemSecurity security = Directory.Exists(path)
            ? new DirectoryInfo(path).GetAccessControl(sections)
            : new FileInfo(path).GetAccessControl(sections);
        return !trusted.Contains(security.GetOwner(typeof(SecurityIdentifier)))
            || security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
                .Cast<FileSystemAccessRule>()
                .Any(rule => rule.AccessControlType == AccessControlType.Allow
                    && !rule.PropagationFlags.HasFlag(PropagationFlags.InheritOnly)
                    && (rule.FileSystemRights & changes) != 0
                    && !trusted.Contains(rule.IdentityReference));
    }
}
