using System.Net;
using System.Security.Cryptography.X509Certificates;
using Tdkd.TestSupport.Upstream;

namespace Tdkd.Broker.Tests.TestSupport;

public sealed class FakeUpstreamTests
{
    [Fact]
    public async Task Records_the_request_and_returns_the_chosen_answer()
    {
        await using var upstream = await FakeUpstream.StartAsync();
        upstream.Respond = _ => new FakeResponse(429, """{"error":"sample"}""")
        {
            Headers = new Dictionary<string, string> { ["Retry-After"] = "1" },
        };
        using var client = new HttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{upstream.Origin}/v1/sample?a=%2F")
        {
            Content = new StringContent("sample body"),
            Headers = { { "X-Sample", "1" } },
        };

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.Equal("1", response.Headers.GetValues("Retry-After").Single());
        Assert.Equal("""{"error":"sample"}""", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var recorded = Assert.Single(upstream.Requests);
        Assert.Equal(("POST", "/v1/sample?a=%2F", "sample body"), (recorded.Method, recorded.Target, recorded.BodyText));
        Assert.Equal("1", recorded.Headers["x-sample"]);
    }

    [Fact]
    public async Task Tls_is_trusted_only_through_its_own_authority()
    {
        using var authority = new TestCertificateAuthority();
        using var certificate = authority.IssueServerCertificate();
        await using var upstream = await FakeUpstream.StartAsync(certificate);

        using var trusting = ClientTrusting(authority);
        Assert.Equal("{}", await trusting.GetStringAsync(upstream.Origin, TestContext.Current.CancellationToken));

        using var otherAuthority = new TestCertificateAuthority();
        using var mistrusting = ClientTrusting(otherAuthority);
        await Assert.ThrowsAsync<HttpRequestException>(
            () => mistrusting.GetStringAsync(upstream.Origin, TestContext.Current.CancellationToken));
        Assert.Single(upstream.Requests);
    }

    private static HttpClient ClientTrusting(TestCertificateAuthority authority) => new(new SocketsHttpHandler
    {
        UseProxy = false,
        SslOptions =
        {
            CertificateChainPolicy = new X509ChainPolicy
            {
                TrustMode = X509ChainTrustMode.CustomRootTrust,
                CustomTrustStore = { X509Certificate2.CreateFromPem(authority.CertificatePem) },
                RevocationMode = X509RevocationMode.NoCheck,
            },
        },
    });
}
