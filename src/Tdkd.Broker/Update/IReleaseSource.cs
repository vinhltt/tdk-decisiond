namespace Tdkd.Broker.Update;

/// <summary>
/// Where releases come from. Nothing it returns is trusted: the signature, the checksums and the version of the programs are
/// checked afterwards.
/// </summary>
internal interface IReleaseSource : IDisposable
{
    /// <exception cref="UpdateException">There is no release, or the source cannot be reached.</exception>
    Task<Version> FindLatestAsync(CancellationToken cancellationToken);

    /// <summary>Returns the content of one file of a release.</summary>
    /// <exception cref="UpdateException">
    /// The file does not exist, is longer than <paramref name="maxBytes"/>, or cannot be downloaded.
    /// </exception>
    Task<byte[]> DownloadAsync(Version version, string asset, int maxBytes, CancellationToken cancellationToken);
}
