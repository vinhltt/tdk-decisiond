using System.Security.Cryptography;
using Tdkd.Contracts.Release;
using Tdkd.TestSupport;

namespace Tdkd.Contracts.Tests.Release;

public class ReleaseSignatureTests
{
    private static readonly byte[] Checksums = File.ReadAllBytes(SignatureFixture.ChecksumsFile);
    private static readonly byte[] Signature = File.ReadAllBytes(SignatureFixture.SignatureFile);
    private static readonly string PublicKey = File.ReadAllText(SignatureFixture.PublicKeyFile);

    [Fact]
    public void Accepts_signatures_made_by_openssl()
    {
        Assert.True(ReleaseSignature.Verify(Checksums, Signature, PublicKey));
        Assert.True(ReleaseSignature.Verify(
            Checksums, File.ReadAllBytes(SignatureFixture.ShortIntegerSignatureFile), PublicKey));
    }

    [Fact]
    public void Refuses_changed_content()
    {
        var changed = (byte[])Checksums.Clone();
        changed[0] ^= 1;

        Assert.False(ReleaseSignature.Verify(changed, Signature, PublicKey));
        Assert.False(ReleaseSignature.Verify([.. Checksums, (byte)'\n'], Signature, PublicKey));
    }

    [Fact]
    public void Refuses_a_signature_changed_in_any_byte()
    {
        for (var i = 0; i < Signature.Length; i++)
        {
            var changed = (byte[])Signature.Clone();
            changed[i] ^= 1;
            Assert.False(ReleaseSignature.Verify(Checksums, changed, PublicKey), $"byte {i}");
        }
    }

    [Fact]
    public void Refuses_a_signature_from_another_key()
    {
        Assert.False(ReleaseSignature.Verify(
            Checksums, File.ReadAllBytes(SignatureFixture.OtherKeySignatureFile), PublicKey));
    }

    [Fact]
    public void Refuses_bytes_that_are_not_a_der_signature()
    {
        Assert.False(ReleaseSignature.Verify(Checksums, [], PublicKey));
        Assert.False(ReleaseSignature.Verify(Checksums, new byte[64], PublicKey));
    }

    [Fact]
    public void Refuses_a_key_on_another_curve()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        var signature = key.SignData(Checksums, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);

        Assert.Throws<CryptographicException>(
            () => ReleaseSignature.Verify(Checksums, signature, key.ExportSubjectPublicKeyInfoPem()));
    }
}
