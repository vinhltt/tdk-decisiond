namespace Tdkd.Contracts.Upstream;

/// <summary>
/// One allowed method and path. <paramref name="Path"/> is matched as an exact string and may hold
/// <see cref="AccountIdPlaceholder"/>.
/// </summary>
/// <remarks>
/// The client always sends <paramref name="Path"/> literally, placeholder included. At unlock the broker calls
/// <see cref="ResolvePath"/> once with the account id from the vault; from then on the upstream path is a fixed string, so
/// matching stays exact and the client never learns or chooses the account.
/// </remarks>
/// <param name="FixedModel">Model named by the path itself; null when the request body names the model.</param>
public sealed record RouteTemplate(string Method, string Path, string? FixedModel = null)
{
    public const string AccountIdPlaceholder = "{account_id}";

    private const int MaxAccountIdLength = 64;

    public bool NeedsAccountId => Path.Contains(AccountIdPlaceholder, StringComparison.Ordinal);

    /// <summary>Accepts only characters that cannot change the shape of a path.</summary>
    public static bool IsValidAccountId(string accountId) =>
        accountId.Length is > 0 and <= MaxAccountIdLength
        && accountId.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    /// <summary>Returns the upstream path with the account id filled in.</summary>
    /// <exception cref="ArgumentException">The route needs an account id and none, or an invalid one, was given.</exception>
    public string ResolvePath(string? accountId)
    {
        if (!NeedsAccountId)
        {
            return Path;
        }

        if (accountId is null || !IsValidAccountId(accountId))
        {
            throw new ArgumentException("This route needs a valid account id", nameof(accountId));
        }

        return Path.Replace(AccountIdPlaceholder, accountId, StringComparison.Ordinal);
    }
}
