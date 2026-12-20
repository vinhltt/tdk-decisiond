using System.Globalization;
using System.Text;
using Tdkd.Broker.Commands;
using Tdkd.Broker.Daemon;
using Tdkd.Contracts;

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

    /// <summary>
    /// Reads the list for somebody who wants to know or to keep it. The service itself refuses to start with a list that it cannot
    /// read; see <see cref="Unusable"/>.
    /// </summary>
    /// <param name="problem">Why the list cannot be read, or null. A list without an entry is no problem.</param>
    /// <returns>The accounts in order, and none when there is a problem.</returns>
    public static IReadOnlyList<string> Read(string path, out string? problem)
    {
        try
        {
            problem = null;
            return [.. Parse(File.ReadAllText(path)).Order()];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            problem = exception.Message;
        }
        catch (FormatException exception)
        {
            problem = $"{path} is damaged: {exception.Message}";
        }

        return [];
    }

    /// <summary>The service starts with no other list in its place, so that nobody gets in and the log says why.</summary>
    public static CommandException Unusable(string path, Exception cause) => new(
        $"{path} does not say who may use the service ({cause.Message.TrimEnd('.')}). Write it again with "
        + $"'{ServicePlatform.AdministratorCommand("service install --user <name>")}'.",
        ExitCodes.InvalidUsage);

    private static bool IsAccount(string entry) => IsUserId(entry) || IsSecurityIdentifier(entry);

    /// <summary>Only the one way in which the number of a caller is written, so that a comparison finds it.</summary>
    private static bool IsUserId(string entry) =>
        uint.TryParse(entry, NumberStyles.None, CultureInfo.InvariantCulture, out var id)
        && entry == id.ToString(CultureInfo.InvariantCulture);

    /// <summary>For example <c>S-1-5-21-1004336348-1177238915-682003330-1001</c>.</summary>
    private static bool IsSecurityIdentifier(string entry) =>
        entry.Split('-') is ["S", "1", _, _, ..] parts && parts.Skip(1).All(part => part.Length > 0 && part.All(char.IsAsciiDigit));
}
