using System.Security.Cryptography;

namespace Tdkd.Contracts.Release;

/// <summary>
/// The release signature: ECDSA P-256 over the SHA-256 of <see cref="ReleaseAssets.Checksums"/>, stored as DER. It is the
/// output of <c>openssl dgst -sha256 -sign</c>, and <c>openssl dgst -sha256 -verify</c> accepts it.
/// </summary>
public static class ReleaseSignature
{
    /// <summary>Returns false for a wrong key, changed content, or bytes that are not a DER signature.</summary>
    /// <param name="publicKeyPem">A PEM "PUBLIC KEY" block with a P-256 key.</param>
    /// <exception cref="CryptographicException">The public key is unusable, or is not a P-256 key.</exception>
    public static bool Verify(ReadOnlySpan<byte> checksums, ReadOnlySpan<byte> signature, ReadOnlySpan<char> publicKeyPem)
    {
        using var key = ECDsa.Create();
        key.ImportFromPem(publicKeyPem);
        if (key.ExportParameters(includePrivateParameters: false).Curve.Oid.Value != ECCurve.NamedCurves.nistP256.Oid.Value)
        {
            throw new CryptographicException("The release key must be an ECDSA P-256 key");
        }

        return key.VerifyData(checksums, signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
    }
}
