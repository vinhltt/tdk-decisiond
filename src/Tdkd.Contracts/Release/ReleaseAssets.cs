namespace Tdkd.Contracts.Release;

/// <summary>Names of the files attached to a GitHub release. The install scripts use the same names.</summary>
/// <remarks>
/// <see cref="Checksums"/> has the format of <c>sha256sum</c> and holds no version. An old signed file could therefore be
/// served again under a new release. So after checking the signature and the checksum, every verifier also runs the
/// downloaded <c>tdkd --version</c>, which prints the bare version and a newline, and compares it with the requested version
/// before it replaces anything.
/// </remarks>
public static class ReleaseAssets
{
    public const string Checksums = "SHA256SUMS";
    public const string Signature = "SHA256SUMS.sig";

    /// <summary>
    /// The platform part of the binary names. The Linux binaries are static and run on every distribution, so their names
    /// carry no libc, although the runtime identifier they were built for is <c>linux-musl-*</c>. Do not derive a name from
    /// <see cref="System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier"/>.
    /// </summary>
    public static IReadOnlyList<string> Platforms { get; } =
        ["linux-x64", "linux-arm64", "osx-x64", "osx-arm64", "win-x64"];

    public static string ClientBinary(string platform) => BinaryName("tdkd", platform);

    public static string BrokerBinary(string platform) => BinaryName("tdkd-broker", platform);

    /// <summary>The git tag and GitHub release name for a version such as <c>1.0.0</c>.</summary>
    public static string TagFor(string version) => $"v{version}";

    private static string BinaryName(string program, string platform)
    {
        if (!Platforms.Contains(platform))
        {
            throw new ArgumentException($"No release binary exists for {platform}", nameof(platform));
        }

        var extension = platform.StartsWith("win-", StringComparison.Ordinal) ? ".exe" : "";
        return $"{program}-{platform}{extension}";
    }
}
