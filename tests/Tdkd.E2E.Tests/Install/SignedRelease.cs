using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Tdkd.Contracts;
using Tdkd.Contracts.Release;
using Tdkd.TestSupport;

namespace Tdkd.E2E.Tests.Install;

/// <summary>A release key pair that exists only in one test.</summary>
internal sealed class ThrowawayKey : IDisposable
{
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    public string PublicPem => _key.ExportSubjectPublicKeyInfoPem();

    /// <summary>Signs like <c>openssl dgst -sha256 -sign</c>.</summary>
    public byte[] Sign(byte[] content) =>
        _key.SignData(content, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);

    public void Dispose() => _key.Dispose();
}

/// <summary>The files of a release that holds the published programs under test, for the platform of this machine.</summary>
internal sealed class SignedRelease
{
    private static readonly string Platform = CurrentPlatform();

    private SignedRelease(string version, Dictionary<string, byte[]> files)
    {
        Version = version;
        Files = files;
    }

    public static string ClientAsset { get; } = ReleaseAssets.ClientBinary(Platform);

    public static string BrokerAsset { get; } = ReleaseAssets.BrokerBinary(Platform);

    /// <summary>The version both programs print.</summary>
    public string Version { get; }

    public Dictionary<string, byte[]> Files { get; }

    public static async Task<SignedRelease> CreateAsync(ThrowawayKey key)
    {
        var release = new SignedRelease(
            await ReadVersionAsync(PublishedBinaries.Client),
            new Dictionary<string, byte[]>
            {
                [ClientAsset] = await File.ReadAllBytesAsync(PublishedBinaries.Client),
                [BrokerAsset] = await File.ReadAllBytesAsync(PublishedBinaries.Broker),
            });
        release.Sign(key);
        return release;
    }

    /// <summary>Writes the checksums of the current files and signs them.</summary>
    public void Sign(ThrowawayKey key)
    {
        var lines = Files.Where(file => file.Key.StartsWith("tdkd", StringComparison.Ordinal))
            .Select(file => $"{Convert.ToHexStringLower(SHA256.HashData(file.Value))}  {file.Key}\n");
        Files[ReleaseAssets.Checksums] = Encoding.ASCII.GetBytes(string.Concat(lines));
        Files[ReleaseAssets.Signature] = key.Sign(Files[ReleaseAssets.Checksums]);
    }

    public static async Task<string> ReadVersionAsync(string program)
    {
        var result = await ProcessRunner.RunAsync(program, ["--version"]);
        Assert.Equal(ExitCodes.Success, result.ExitCode);
        return result.StandardOutput.Trim();
    }

    private static string CurrentPlatform()
    {
        var system = OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsMacOS() ? "osx" : "linux";
        return $"{system}-{RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant()}";
    }
}
