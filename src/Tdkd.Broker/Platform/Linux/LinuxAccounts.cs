using System.Globalization;
using Tdkd.Broker.Daemon;

namespace Tdkd.Broker.Platform.Linux;

internal sealed record LinuxAccount(string Name, uint UserId, uint GroupId)
{
    /// <summary>The user id in the form of <see cref="BrokerPeer.Account"/>.</summary>
    public string Account => UserId.ToString(CultureInfo.InvariantCulture);
}

/// <summary>The accounts of this machine, from the text of <c>/etc/passwd</c>.</summary>
/// <remarks>The C library is not asked, because the static program cannot load what it needs for a directory service.</remarks>
internal sealed class LinuxAccounts
{
    private const string PasswordFile = "/etc/passwd";

    private readonly IReadOnlyList<LinuxAccount> _accounts;

    public LinuxAccounts(string text) =>
        _accounts =
        [
            // name:password:user id:group id:comment:home:shell
            .. from line in text.Split('\n')
               let fields = line.Split(':')
               where fields.Length > 3
               let userId = ParseId(fields[2])
               let groupId = ParseId(fields[3])
               where userId is not null && groupId is not null
               select new LinuxAccount(fields[0], userId.Value, groupId.Value),
        ];

    public static LinuxAccounts Read() => new(File.ReadAllText(PasswordFile));

    /// <summary>The first line of a name counts, as in the C library.</summary>
    public LinuxAccount? Find(string name) => _accounts.FirstOrDefault(account => account.Name == name);

    public LinuxAccount? Find(uint userId) => _accounts.FirstOrDefault(account => account.UserId == userId);

    private static uint? ParseId(string text) =>
        uint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : null;
}
