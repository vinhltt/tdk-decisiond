using System.Security.Cryptography;
using System.Text;
using Tdkd.Broker.Update;
using Tdkd.TestSupport;

namespace Tdkd.Broker.Tests.Update;

public sealed class SignedChecksumsTests : IDisposable
{
    private const string Asset = "tdkd-linux-x64";

    private static readonly byte[] Content = "sample"u8.ToArray();
    private static readonly string Hash = Convert.ToHexStringLower(SHA256.HashData(Content));

    private readonly SampleKey _key = new();

    private static byte[] Checksums => File.ReadAllBytes(SignatureFixture.ChecksumsFile);

    private static string PublicKey => File.ReadAllText(SignatureFixture.PublicKeyFile);

    public void Dispose() => _key.Dispose();

    [Fact]
    public void Signatures_made_by_openssl_are_accepted()
    {
        SignedChecksums.Verify(Checksums, File.ReadAllBytes(SignatureFixture.SignatureFile), PublicKey);
        SignedChecksums.Verify(Checksums, File.ReadAllBytes(SignatureFixture.ShortIntegerSignatureFile), PublicKey);
    }

    [Fact]
    public void A_signature_of_another_key_is_refused() =>
        AssertRefused(Checksums, File.ReadAllBytes(SignatureFixture.OtherKeySignatureFile));

    [Fact]
    public void A_single_changed_byte_is_refused()
    {
        var signature = File.ReadAllBytes(SignatureFixture.SignatureFile);
        var changedList = Checksums;
        changedList[0] ^= 1;
        var changedSignature = signature.ToArray();
        changedSignature[^1] ^= 1;

        AssertRefused(changedList, signature);
        AssertRefused(Checksums, changedSignature);
        AssertRefused([.. Checksums, (byte)'\n'], signature);
    }

    [Fact]
    public void Bytes_that_are_no_signature_are_refused()
    {
        AssertRefused(Checksums, []);
        AssertRefused(Checksums, "<html>not found</html>"u8.ToArray());
    }

    [Fact]
    public void A_file_with_the_signed_checksum_is_accepted() =>
        Sign($"{new string('0', 64)}  other\n{Hash}  {Asset}\n").Check(Asset, SHA256.HashData(Content));

    [Theory]
    [InlineData("")]
    [InlineData("{0}  tdkd-linux-x64.old\n")]
    [InlineData("{0}  x/tdkd-linux-x64\n")]
    [InlineData("{0} *tdkd-linux-x64\n")]
    [InlineData("{0}\n  tdkd-linux-x64\n")]
    [InlineData("{0}  tdkd-linux-x64\n{0}  tdkd-linux-x64\n")]
    [InlineData("0000000000000000000000000000000000000000000000000000000000000000  tdkd-linux-x64\n")]
    public void A_file_without_exactly_one_matching_line_is_refused(string list)
    {
        var checksums = Sign(list.Replace("{0}", Hash, StringComparison.Ordinal));

        Assert.Throws<ReleaseVerificationException>(() => checksums.Check(Asset, SHA256.HashData(Content)));
    }

    private static void AssertRefused(byte[] checksums, byte[] signature) =>
        Assert.Throws<ReleaseVerificationException>(() => SignedChecksums.Verify(checksums, signature, PublicKey));

    private SignedChecksums Sign(string list)
    {
        var bytes = Encoding.ASCII.GetBytes(list);
        return SignedChecksums.Verify(bytes, _key.Sign(bytes), _key.PublicPem);
    }
}
