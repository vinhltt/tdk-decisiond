using System.Globalization;

namespace Tdkd.Client.Platform;

/// <summary>User and group names from the text of <c>/etc/passwd</c> and <c>/etc/group</c>.</summary>
/// <remarks>Accounts that exist only in a directory service such as LDAP have no name here.</remarks>
internal sealed class UnixAccounts
{
    private readonly Dictionary<string, uint> _userIds = new(StringComparer.Ordinal);
    private readonly Dictionary<uint, string> _userNames = [];
    private readonly List<(string Name, uint Id, string[] Members)> _groups = [];

    /// <param name="passwd">Content of <c>/etc/passwd</c>; null when it cannot be read.</param>
    /// <param name="group">Content of <c>/etc/group</c>; null when it cannot be read.</param>
    public UnixAccounts(string? passwd, string? group)
    {
        // name:password:uid:gid:comment:home:shell. The first line for a name or a number wins, as in the C library.
        foreach (var fields in Lines(passwd))
        {
            if (fields.Length >= 3 && TryParseId(fields[2], out var id))
            {
                _userIds.TryAdd(fields[0], id);
                _userNames.TryAdd(id, fields[0]);
            }
        }

        // name:password:gid:member,member
        foreach (var fields in Lines(group))
        {
            if (fields.Length >= 4 && TryParseId(fields[2], out var id))
            {
                _groups.Add((fields[0], id, fields[3].Split(',', StringSplitOptions.RemoveEmptyEntries)));
            }
        }
    }

    public uint? FindUserId(string name) => _userIds.TryGetValue(name, out var id) ? id : null;

    /// <summary>
    /// Names of every group the user can act as: the groups of the current session, and the groups that list the user as a
    /// member. The second kind counts before the next login too, because <c>newgrp</c> and <c>sg</c> join them at any time.
    /// </summary>
    public IReadOnlyList<string> GroupsOf(uint userId, IReadOnlyCollection<uint> sessionGroups)
    {
        var name = _userNames.GetValueOrDefault(userId);
        return
        [
            .. _groups
                .Where(group => sessionGroups.Contains(group.Id) || (name is not null && group.Members.Contains(name)))
                .Select(group => group.Name)
                .Distinct(StringComparer.Ordinal),
        ];
    }

    private static IEnumerable<string[]> Lines(string? text) =>
        (text ?? "").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Where(line => !line.StartsWith('#'))
            .Select(line => line.Split(':'));

    private static bool TryParseId(string text, out uint id) =>
        uint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out id);
}
