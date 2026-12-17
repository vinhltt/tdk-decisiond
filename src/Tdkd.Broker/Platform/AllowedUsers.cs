using System.Globalization;
using System.Text;
using Tdkd.Broker.Daemon;

namespace Tdkd.Broker.Platform;

/// <summary>
/// The list of users who may use the service. Only an administrator can write the file, and the service reads it once when
/// it starts. A user is an account in the form of <see cref="BrokerPeer.Account"/>, so the service compares it with what the
/// system says about a caller.
/// </summary>
internal static class AllowedUsers
{
    public const string FileName = "allowed-users";

    private const char Comment = '#';

    /// <summary>One user per line: the account, and the name for the people who read it.</summary>
    public static byte[] Format(IEnumerable<(string Account, string Name)> users)
    {
        var text = new StringBuilder(
            "# Users who may use the broker service. 'tdkd-broker service install --user <name>' writes this file.\n");
        foreach (var (account, name) in users)
        {
            text.Append(CultureInfo.InvariantCulture, $"{account} {Comment} {name}\n");
        }

        return Encoding.UTF8.GetBytes(text.ToString());
    }

    /// <exception cref="FormatException">
    /// A line is not an account. Nobody is admitted then, because the list may have been cut off or mixed up.
    /// </exception>
    public static IReadOnlySet<string> Parse(string text)
    {
        var accounts = new HashSet<string>(StringComparer.Ordinal);
        foreach (var line in text.Split('\n'))
        {
            var entry = line.Split(Comment)[0].Trim();
            if (entry.Length > 0)
            {
                accounts.Add(IsAccount(entry) ? entry : throw new FormatException("A line is not an account"));
            }
        }

        return accounts;
    }

    private static bool IsAccount(string entry) => IsUserId(entry) || IsSecurityIdentifier(entry);

    /// <summary>Only the one way in which the number of a caller is written, so that a comparison finds it.</summary>
    private static bool IsUserId(string entry) =>
        uint.TryParse(entry, NumberStyles.None, CultureInfo.InvariantCulture, out var id)
        && entry == id.ToString(CultureInfo.InvariantCulture);

    /// <summary>For example <c>S-1-5-21-1004336348-1177238915-682003330-1001</c>.</summary>
    private static bool IsSecurityIdentifier(string entry) =>
        entry.Split('-') is ["S", "1", _, _, ..] parts && parts.Skip(1).All(part => part.Length > 0 && part.All(char.IsAsciiDigit));
}
