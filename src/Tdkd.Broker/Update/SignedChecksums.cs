using System.Security.Cryptography;
using System.Text;
using Tdkd.Contracts.Release;

namespace Tdkd.Broker.Update;

/// <summary>The checksums of a release, after their signature was found to be valid.</summary>
internal sealed class SignedChecksums
{
    public const int MaxChecksumsBytes = 64 * 1024;
    public const int MaxSignatureBytes = 1024;

    private const int HashLength = 2 * SHA256.HashSizeInBytes;

    private readonly string[] _lines;

    private SignedChecksums(string text) => _lines = text.Split('\n');

    /// <exception cref="ReleaseVerificationException">The signature was not made for this content by the owner of the key.</exception>
    public static SignedChecksums Verify(ReadOnlySpan<byte> checksums, ReadOnlySpan<byte> signature, string publicKeyPem) =>
        ReleaseSignature.Verify(checksums, signature, publicKeyPem)
            ? new SignedChecksums(Encoding.ASCII.GetString(checksums))
            : throw new ReleaseVerificationException(
                $"The signature of {ReleaseAssets.Checksums} is not valid, so this is not a release of tdkd. Nothing was changed.");

    /// <exception cref="ReleaseVerificationException">
    /// The content differs from the signed checksum, or the list does not name the file exactly once.
    /// </exception>
    public void Check(string asset, ReadOnlySpan<byte> sha256)
    {
        // A line is the hash in lower case, two spaces and the name, as sha256sum writes it.
        var entries = _lines.Where(line => line.Length > HashLength && line[HashLength..] == $"  {asset}").ToList();
        if (entries.Count != 1 || entries[0][..HashLength] != Convert.ToHexStringLower(sha256))
        {
            throw new ReleaseVerificationException(
                $"The checksum of {asset} is not the one in {ReleaseAssets.Checksums}. Nothing was changed.");
        }
    }
}
