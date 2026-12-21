using System.Globalization;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Tdkd.Broker.Commands;
using Tdkd.Broker.Platform.MacOS;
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

    /// <summary>The rule for the folder that holds the programs and for each program in it, and for what an update puts there.</summary>
    public static Action<string> RuleFor(bool isServiceFolder) =>
        isServiceFolder ? RequireExclusiveForService : RequireExclusiveChain;

    /// <exception cref="CommandException">Someone else can change the file or folder.</exception>
    public static void RequireExclusive(string path)
    {
        var othersCanWrite = OperatingSystem.IsWindows()
            ? OthersCanWriteWindows(path, CurrentUserAndAdministrators(), AnyChange)
            : OthersCanChange(path, UnixFile.CurrentUser);
        if (othersCanWrite)
        {
            throw Refusal($"Another user can change {path} and could replace a program after it was checked.");
        }
    }

    /// <summary>
    /// Like <see cref="RequireExclusive"/>, and for everything on the way to <paramref name="path"/> as well: who can rename a folder
    /// or a link can put another one that leads to other programs in its place. A folder that everybody may write to and that has
    /// the sticky bit, such as /tmp, is no harm, because only the owner of an entry can rename it.
    /// </summary>
    /// <exception cref="CommandException">Someone else can change the path or something on the way to it.</exception>
    public static void RequireExclusiveChain(string path)
    {
        RequireExclusive(path);
        if (OperatingSystem.IsWindows())
        {
            // Only the folder itself is judged here. RequireAdministratorsOnly looks at the folders above as well.
            return;
        }

        if (FindChangeableOnTheWay(path, UnixFile.CurrentUser) is { } changeable)
        {
            throw Refusal(
                $"Another user can change {changeable} on the way to {path}, and could replace a program after it was checked.");
        }
    }

    /// <summary>
    /// For the folder of the broker service, and for each program in it. On Windows the user who asks is not trusted there, because
    /// the other programs of that user would get the rights of the service with it. Elsewhere only root gets this far with a folder
    /// that is as it should be, so the rule is that of <see cref="RequireExclusiveChain"/>.
    /// </summary>
    /// <exception cref="CommandException">Someone else can change the path or something on the way to it.</exception>
    public static void RequireExclusiveForService(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            RequireAdministratorsOnly(path);
        }
        else
        {
            RequireExclusiveChain(path);
        }
    }

    /// <summary>
    /// For a program that runs as root. The user who asks is not trusted here, because the other programs of that user have the
    /// same rights.
    /// </summary>
    /// <returns>The path, or what others than root can change on the way to it, and null when only root can.</returns>
    [UnsupportedOSPlatform("windows")]
    public static string? FindChangeableByOthersThanRoot(string path) => FindChangeable(path, user: 0);

    /// <param name="user">Trusted besides root.</param>
    [UnsupportedOSPlatform("windows")]
    internal static bool OthersCanChange(string path, uint user) => OthersCanWriteOnUnix(path, user, ancestor: false);

    /// <param name="user">Trusted besides root.</param>
    /// <returns>The path, or what others can change on the way to it, and null when nobody else can change any of it.</returns>
    [UnsupportedOSPlatform("windows")]
    internal static string? FindChangeable(string path, uint user) =>
        OthersCanChange(path, user) ? path : FindChangeableOnTheWay(path, user);

    /// <summary>
    /// How to take away what others may do on Linux and macOS, for the folder alone. They may have put something into it. Its owner
    /// and its rights are what the install script and the service tell it by, and giving it to root would make it look trusted.
    /// </summary>
    /// <param name="owner">Who has to own the folder.</param>
    public static string Remedy(string owner) =>
        $"The folder itself must belong to {owner}; 'chmod go-w' takes the write access of others away, and "
        + (OperatingSystem.IsMacOS() ? "'chmod -N'" : "'setfacl -b'") + " takes away the extra access rules of an ACL. Leave the owner "
        + "and the rights of what is in it as they are, because they show what others could have changed.";

    /// <summary>
    /// Finds what others can change on the way to a path, besides the path itself. That is every folder in which the system looks
    /// up a name, also one that only holds a link: who can change it can lead the path somewhere else later. A link counts as
    /// well when it belongs to somebody else, because its owner can replace it in a folder that everybody may write to.
    /// </summary>
    [UnsupportedOSPlatform("windows")]
    private static string? FindChangeableOnTheWay(string path, uint user)
    {
        var lookup = PathLookup.Of(path);
        return lookup.Folders.FirstOrDefault(folder => OthersCanWriteOnUnix(folder, user, ancestor: true))
            ?? lookup.Links.FirstOrDefault(link => UnixFile.FindEntry(link) is not { } entry || !IsTrusted(entry.Owner, user));
    }

    [UnsupportedOSPlatform("windows")]
    private static bool IsTrusted(uint owner, uint user) => owner == 0 || owner == user;

    private static CommandException Refusal(string problem) => new(
        problem + " Nothing was changed. "
        + (OperatingSystem.IsWindows()
            ? "Remove the write access of other users."
            : Remedy("you")),
        ExitCodes.UnsafeEnvironment);

    [UnsupportedOSPlatform("windows")]
    private static bool OthersCanWriteOnUnix(string path, uint user, bool ancestor) =>
        OthersCanWrite(
            UnixFile.Read(path),
            user,
            // The members of a group are kept in the directory service of macOS and not in these files, so there no group is private.
            OperatingSystem.IsMacOS() ? [] : ReadLines("/etc/passwd"),
            OperatingSystem.IsMacOS() ? [] : ReadLines("/etc/group"),
            PosixAcl.Read(path),
            ancestor)
        || (OperatingSystem.IsMacOS() && MacAccessList.OthersCanChange(path, user));

    /// <param name="accounts">Lines of <c>/etc/passwd</c>.</param>
    /// <param name="groups">Lines of <c>/etc/group</c>.</param>
    /// <param name="acl">The extended ACL of the file, as stored, or null when it has none.</param>
    /// <param name="ancestor">The file is a folder on the way to the one that holds the programs.</param>
    [UnsupportedOSPlatform("windows")]
    internal static bool OthersCanWrite(
        UnixFile file, uint user, IReadOnlyList<string> accounts, IReadOnlyList<string> groups, byte[]? acl = null, bool ancestor = false)
    {
        if (!IsTrusted(file.Owner, user))
        {
            return true;
        }

        // Only the owner of an entry may rename or delete it in such a folder, and the entry below is checked in turn.
        if (ancestor && file.Mode.HasFlag(UnixFileMode.StickyBit))
        {
            return false;
        }

        if (file.Mode.HasFlag(UnixFileMode.OtherWrite))
        {
            return true;
        }

        // With an ACL the group part of the mode is the mask, so the right of the group is the one of its own entry.
        AclWriters? writers;
        try
        {
            writers = acl is null ? null : PosixAcl.Parse(acl);
        }
        catch (FormatException)
        {
            // An access list that cannot be read cannot be shown to be harmless.
            return true;
        }

        var groupWrites = writers?.GroupOwner ?? file.Mode.HasFlag(UnixFileMode.GroupWrite);
        // No group is trusted because of its number: the group of root counts as private when root is alone in it, like any other.
        if (groupWrites && !IsPrivateGroup(file.Group, user, accounts, groups))
        {
            return true;
        }

        return writers is not null
            && (writers.Users.Any(id => id != 0 && id != user)
                || writers.Groups.Any(id => !IsPrivateGroup(id, user, accounts, groups)));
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
    public static void GiveToAdministrators(string path)
    {
        var administrators = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        if (Directory.Exists(path))
        {
            var folder = new DirectorySecurity();
            folder.SetOwner(administrators);
            new DirectoryInfo(path).SetAccessControl(folder);
            return;
        }

        var security = new FileSecurity();
        security.SetOwner(administrators);
        new FileInfo(path).SetAccessControl(security);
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
