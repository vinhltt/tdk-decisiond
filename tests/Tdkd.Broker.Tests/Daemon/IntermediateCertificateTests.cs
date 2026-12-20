using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Tdkd.Contracts.Protocol;
using Tdkd.TestSupport.Upstream;

namespace Tdkd.Broker.Tests.Daemon;

/// <summary>
/// The certificate of a server can name an address where the certificate between it and the authority can be downloaded. The
/// server chooses that address, so the process that holds the keys must not go there.
/// </summary>
public sealed class IntermediateCertificateTests
{
    public IntermediateCertificateTests() => BrokerWorld.RequireSystem();

    [Fact]
    public async Task A_missing_one_is_not_downloaded_and_the_error_says_who_has_to_send_it()
    {
        await using var download = await FakeUpstream.StartAsync();
        using var chain = new Chain($"{download.Origin}/intermediate.crt");
        download.Respond = _ => new FakeResponse(200, "")
        {
            BinaryBody = chain.Intermediate.RawData,
            Headers = new Dictionary<string, string> { ["Content-Type"] = "application/pkix-cert" },
        };
        await using var upstream = await FakeUpstream.StartAsync(chain.Server);
        await using var world = new BrokerWorld();
        var broker = await world.UnlockAsync(
            world.Vault(world.ProfileFor(upstream.Origin, caPem: chain.Authority.ExportCertificatePem())));

        var answer = await broker.ForwardAsync();

        Assert.Equal((502, BrokerErrorCodes.UpstreamTlsFailed), (answer.Status, answer.Error));
        Assert.Contains("The server has to send every intermediate certificate itself", answer.Body);
        Assert.Empty(download.Requests);
        Assert.Empty(upstream.Requests);
    }

    [Fact]
    public async Task A_server_that_sends_it_is_trusted()
    {
        // The server of this test would put the certificate into the store of the whole computer there.
        Assert.SkipWhen(OperatingSystem.IsWindows(), "A server on Windows stores the certificates it sends");
        using var chain = new Chain("http://127.0.0.1:9/intermediate.crt");
        await using var upstream = await FakeUpstream.StartAsync(chain.Server, [chain.Intermediate]);
        await using var world = new BrokerWorld();
        var broker = await world.UnlockAsync(
            world.Vault(world.ProfileFor(upstream.Origin, caPem: chain.Authority.ExportCertificatePem())));

        Assert.Equal(200, (await broker.ForwardAsync()).Status);
    }

    /// <summary>An authority, a certificate it signed for another authority, and one of a server that this one signed.</summary>
    private sealed class Chain : IDisposable
    {
        private static readonly DateTimeOffset NotBefore = DateTimeOffset.UtcNow.AddHours(-1);
        private static readonly DateTimeOffset NotAfter = DateTimeOffset.UtcNow.AddDays(1);

        /// <param name="download">Address of the intermediate certificate, as the one of the server names it.</param>
        public Chain(string download)
        {
            // A name of its own for each, so that no certificate of an earlier run fits.
            var name = Guid.NewGuid().ToString("N");
            using var authorityKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            Authority = AuthorityRequest($"CN=sample authority {name}", authorityKey).CreateSelfSigned(NotBefore, NotAfter);

            using var intermediateKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            using var intermediate = AuthorityRequest($"CN=sample intermediate {name}", intermediateKey)
                .Create(Authority, NotBefore, NotAfter, RandomNumberGenerator.GetBytes(16));
            Intermediate = X509CertificateLoader.LoadCertificate(intermediate.RawData);
            using var issuer = intermediate.CopyWithPrivateKey(intermediateKey);

            using var serverKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var request = new CertificateRequest("CN=sample upstream", serverKey, HashAlgorithmName.SHA256);
            var names = new SubjectAlternativeNameBuilder();
            names.AddIpAddress(IPAddress.Loopback);
            request.CertificateExtensions.Add(names.Build());
            request.CertificateExtensions.Add(new X509AuthorityInformationAccessExtension(null, [download]));
            using var server = request.Create(issuer, NotBefore, NotAfter, RandomNumberGenerator.GetBytes(16));
            using var withKey = server.CopyWithPrivateKey(serverKey);

            // Windows can use the private key of a server certificate only after a round trip through PKCS #12.
            Server = X509CertificateLoader.LoadPkcs12(withKey.Export(X509ContentType.Pkcs12), null);
        }

        public X509Certificate2 Authority { get; }

        /// <summary>Without its private key, as a server sends it.</summary>
        public X509Certificate2 Intermediate { get; }

        public X509Certificate2 Server { get; }

        public void Dispose()
        {
            Authority.Dispose();
            Intermediate.Dispose();
            Server.Dispose();
        }

        private static CertificateRequest AuthorityRequest(string subject, ECDsa key)
        {
            var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256);
            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
            request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
            request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
            return request;
        }
    }
}
