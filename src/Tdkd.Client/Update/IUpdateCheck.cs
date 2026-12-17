namespace Tdkd.Client.Update;

/// <summary>Finds out whether a newer release exists, for <c>tdkd status</c>. It never downloads or installs anything.</summary>
internal interface IUpdateCheck
{
    /// <summary>
    /// Returns the newest released version when it is newer than <paramref name="currentVersion"/>, and null when this
    /// version is current or the answer is unknown. Network and cache failures count as unknown and never throw.
    /// </summary>
    Task<string?> FindNewerVersionAsync(string currentVersion, CancellationToken cancellationToken);
}
