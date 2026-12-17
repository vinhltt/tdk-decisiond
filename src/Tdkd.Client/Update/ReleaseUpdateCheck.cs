namespace Tdkd.Client.Update;

/// <summary>Placeholder that always answers "unknown", so <c>tdkd status</c> stays silent about updates.</summary>
internal sealed class ReleaseUpdateCheck : IUpdateCheck
{
    public Task<string?> FindNewerVersionAsync(string currentVersion, CancellationToken cancellationToken) =>
        Task.FromResult<string?>(null);
}
