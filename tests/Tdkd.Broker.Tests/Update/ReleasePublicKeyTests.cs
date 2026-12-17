using System.Security.Cryptography;
using Tdkd.Broker.Update;
using Tdkd.TestSupport;

namespace Tdkd.Broker.Tests.Update;

public class ReleasePublicKeyTests
{
    [Fact]
    public void The_embedded_key_is_the_committed_release_key()
    {
        Assert.Equal(File.ReadAllText(RepositoryRoot.PathOf("eng", "release-signing-key.pub.pem")), ReleasePublicKey.ReadPem());
    }

    [Fact]
    public void The_embedded_key_is_a_public_p256_key()
    {
        var pem = ReleasePublicKey.ReadPem();
        using var key = ECDsa.Create();
        key.ImportFromPem(pem);

        Assert.Equal(ECCurve.NamedCurves.nistP256.Oid.Value, key.ExportParameters(false).Curve.Oid.Value);
        Assert.DoesNotContain("PRIVATE", pem);
    }
}
