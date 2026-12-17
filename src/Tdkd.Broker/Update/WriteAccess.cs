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
    /// <exception cref="CommandException">Someone else can change the file or folder.</exception>
    public static void RequireExclusive(string path)
    {
        var othersCanWrite = OperatingSystem.IsWindows()
            ? OthersCanWriteWindows(path)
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

    [SupportedOSPlatform("windows")]
    private static bool OthersCanWriteWindows(string path)
    {
        const FileSystemRights genericWrite = (FileSystemRights)0x40000000;
        const FileSystemRights genericAll = (FileSystemRights)0x10000000;
        const FileSystemRights changes =
            FileSystemRights.WriteData | FileSystemRights.AppendData | FileSystemRights.Delete
            | FileSystemRights.DeleteSubdirectoriesAndFiles | FileSystemRights.ChangePermissions
            | FileSystemRights.TakeOwnership | genericWrite | genericAll;

        using var identity = WindowsIdentity.GetCurrent();
        SecurityIdentifier[] trusted =
        [
            identity.User!,
            new(WellKnownSidType.LocalSystemSid, null),
            new(WellKnownSidType.BuiltinAdministratorsSid, null),
            new("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464"), // TrustedInstaller
        ];
        FileSystemSecurity security = Directory.Exists(path)
            ? new DirectoryInfo(path).GetAccessControl(AccessControlSections.Access)
            : new FileInfo(path).GetAccessControl(AccessControlSections.Access);
        return security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>()
            .Any(rule => rule.AccessControlType == AccessControlType.Allow
                && !rule.PropagationFlags.HasFlag(PropagationFlags.InheritOnly)
                && (rule.FileSystemRights & changes) != 0
                && !trusted.Contains(rule.IdentityReference));
    }
}
