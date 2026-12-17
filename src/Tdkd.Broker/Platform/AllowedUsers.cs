using System.Globalization;
using System.Text;

namespace Tdkd.Broker.Platform;

/// <summary>
/// The list of users who may use the service on systems that identify a user by a number. Only an administrator can write
/// the file, and the service reads it once when it starts.
/// </summary>
internal static class AllowedUsers
{
    public const string FileName = "allowed-users";

    private const char Comment = '#';

    /// <summary>One user per line: the id that the kernel reports for a caller, and the name for the people who read it.</summary>
    public static byte[] Format(IEnumerable<(uint Id, string Name)> users)
    {
        var text = new StringBuilder(
            "# Users who may use the broker service. 'tdkd-broker service install --user <name>' writes this file.\n");
        foreach (var (id, name) in users)
        {
            text.Append(CultureInfo.InvariantCulture, $"{id} {Comment} {name}\n");
        }

        return Encoding.UTF8.GetBytes(text.ToString());
    }

    /// <exception cref="FormatException">
    /// A line is not a user id. Nobody is admitted then, because the list may have been cut off or mixed up.
    /// </exception>
    public static IReadOnlySet<uint> Parse(string text)
    {
        var users = new HashSet<uint>();
        foreach (var line in text.Split('\n'))
        {
            var entry = line.Split(Comment)[0].Trim();
            if (entry.Length == 0)
            {
                continue;
            }

            users.Add(uint.TryParse(entry, NumberStyles.None, CultureInfo.InvariantCulture, out var id)
                ? id
                : throw new FormatException("A line is not a user id"));
        }

        return users;
    }
}
