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

    /// <exception cref="CommandException">Someone else can change the file or folder.</exception>
    public static void RequireExclusive(string path)
    {
        var othersCanWrite = OperatingSystem.IsWindows()
            ? OthersCanWriteWindows(path, CurrentUserAndAdministrators(), AnyChange)
            : OthersCanWriteOnUnix(path, UnixFile.CurrentUser, ancestor: false);
        if (othersCanWrite)
        {
            throw Refusal($"Another user can change {path} and could replace a program after it was checked.");
        }
    }

    /// <summary>
    /// Like <see cref="RequireExclusive"/>, and for every folder above the real place of <paramref name="path"/> as well: who can
    /// rename a folder can put another one with other programs in its place. A folder that everybody may write to and that has the
    /// sticky bit, such as /tmp, is no harm, because only the owner of an entry can rename it.
    /// </summary>
    /// <exception cref="CommandException">Someone else can change the path or a folder above it.</exception>
    public static void RequireExclusiveChain(string path)
    {
        RequireExclusive(path);
        if (OperatingSystem.IsWindows())
        {
            // The check of Windows reads the rights of the folders above on its own.
            return;
        }

        if (FindChangeableParent(path, UnixFile.CurrentUser) is { } parent)
        {
            throw Refusal($"Another user can change {parent}, which holds {path}, and could replace a program after it was checked.");
        }
    }

    /// <summary>
    /// For a program that runs as root. The user who asks is not trusted here, because the other programs of that user have the
    /// same rights.
    /// </summary>
    /// <returns>The path or a folder above its real place, when others than root can change it, and null when only root can.</returns>
    [UnsupportedOSPlatform("windows")]
    public static string? FindChangeableByOthersThanRoot(string path)
    {
        const uint root = 0;
        return OthersCanWriteOnUnix(path, root, ancestor: false) ? path : FindChangeableParent(path, root);
    }

    /// <summary>How to take away what others may do on Linux and macOS.</summary>
    /// <param name="owner">Who has to own everything.</param>
    public static string Remedy(string owner) =>
        $"The folder and the programs must belong to {owner}; 'chmod go-w' takes the write access of others away, and "
        + (OperatingSystem.IsMacOS() ? "'chmod -N'" : "'setfacl -b'") + " takes away the extra access rules of an ACL.";

    [UnsupportedOSPlatform("windows")]
    private static string? FindChangeableParent(string path, uint user)
    {
        for (var parent = Path.GetDirectoryName(PhysicalPath(path)); parent is not null; parent = Path.GetDirectoryName(parent))
        {
            if (OthersCanWriteOnUnix(parent, user, ancestor: true))
            {
                return parent;
            }
        }

        return null;
    }

    private static CommandException Refusal(string problem) => new(
        problem + " Nothing was changed. "
        + (OperatingSystem.IsWindows()
            ? "Remove the write access of other users and try again."
            : Remedy("you")),
        ExitCodes.UnsafeEnvironment);

    [UnsupportedOSPlatform("windows")]
    private static bool OthersCanWriteOnUnix(string path, uint user, bool ancestor) =>
        OthersCanWrite(
            UnixFile.Read(path),
            user,
            ReadLines("/etc/passwd"),
            ReadLines("/etc/group"),
            PosixAcl.Read(path),
            ancestor)
        || (OperatingSystem.IsMacOS() && MacAccessList.OthersCanChange(path, user));

    /// <summary>The path without links in any of its parts, so that the folders above are those of the real place.</summary>
    [UnsupportedOSPlatform("windows")]
    internal static string PhysicalPath(string path)
    {
        const int MaxLinks = 40;
        var pending = new Stack<string>(Path.GetFullPath(path).Split('/', StringSplitOptions.RemoveEmptyEntries).Reverse());
        var current = "/";
        for (var links = 0; pending.Count > 0;)
        {
            var part = pending.Pop();
            if (part == ".")
            {
                continue;
            }

            if (part == "..")
            {
                current = Path.GetDirectoryName(current) ?? "/";
                continue;
            }

            var next = Path.Combine(current, part);
            if (new FileInfo(next).LinkTarget is not { } target)
            {
                current = next;
                continue;
            }

            if (++links > MaxLinks)
            {
                throw new IOException($"{path}: too many links");
            }

            if (Path.IsPathRooted(target))
            {
                current = "/";
            }

            foreach (var piece in target.Split('/', StringSplitOptions.RemoveEmptyEntries).Reverse())
            {
                pending.Push(piece);
            }
        }

        return current;
    }

    /// <param name="accounts">Lines of <c>/etc/passwd</c>.</param>
    /// <param name="groups">Lines of <c>/etc/group</c>.</param>
    [UnsupportedOSPlatform("windows")]
    /// <param name="acl">The extended ACL of the file, as stored, or null when it has none.</param>
    /// <param name="ancestor">The file is a folder above the one that holds the programs.</param>
    internal static bool OthersCanWrite(
        UnixFile file, uint user, IReadOnlyList<string> accounts, IReadOnlyList<string> groups, byte[]? acl = null, bool ancestor = false)
    {
        if (file.Owner != 0 && file.Owner != user)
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
        if (groupWrites && file.Group != 0 && !IsPrivateGroup(file.Group, user, accounts, groups))
        {
            return true;
        }

        return writers is not null
            && (writers.Users.Any(id => id != 0 && id != user)
                || writers.Groups.Any(id => id != 0 && !IsPrivateGroup(id, user, accounts, groups)));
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
