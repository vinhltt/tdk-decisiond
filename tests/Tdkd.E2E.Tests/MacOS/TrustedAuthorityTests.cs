using System.Runtime.Versioning;
using System.Text;
using Tdkd.Contracts;
using Tdkd.E2E.Tests.Support;
using Tdkd.TestSupport;
using Tdkd.TestSupport.Upstream;

namespace Tdkd.E2E.Tests.MacOS;

/// <summary>
/// Somebody made the whole machine trust an authority of their own, as the administrator of a company does to read the traffic of
/// its computers. An ordinary .NET client walks into the trap first, so the trap is known to work.
/// </summary>
[SupportedOSPlatform("macos")]
[Trait("Category", "NeedsAdministrator")]
public sealed class TrustedAuthorityTests
{
    public TrustedAuthorityTests() => MacRequirements.System();

    /// <summary>
    /// The endpoint is declared with the same authority, so the broker would accept the certificate of the proxy as well. Only one
    /// thing keeps the key from the proxy, and that is what this shows: the broker does not connect to it.
    /// </summary>
    [Fact]
    public async Task A_proxy_with_a_certificate_that_everybody_trusts_does_not_see_the_key()
    {
        await MachineTrust.RequireAsync();
        await using var user = new BrokerSandbox();
        using var authority = new TestCertificateAuthority();
        await using var upstream = await StartAsync(authority);
        await using var proxy = new RecordingProxy(authority.IssueServerCertificate());
        await using var trust = await MachineTrust.AddAsync(authority.CertificatePem);
        var variables = new[] { "HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY" }
            .SelectMany(name => new[] { name, name.ToLowerInvariant() })
            .ToDictionary(name => name, _ => (string?)proxy.Address);

        var trapped = SentinelKey.Create();
        await DefaultHttpClient.RunAsync(upstream.Origin, user.FileWith(trapped), variables);
        Assert.True(trapped.IsIn(proxy.Received), "The proxy does not see what an ordinary client sends");
        Assert.Empty(upstream.Requests);
        var connections = proxy.Connections;

        var key = await user.SetUpWithEndpointAsync(upstream.Origin, user.FileWith(authority.CertificatePem));
        BrokerSandbox.AssertSuccess(await user.TryUnlockAsync([], variables), "unlock");
        var answer = await user.RunClientInAsync(null, ["is", "--question", "Is this a sample?"], variables);

        Assert.Equal(ExitCodes.Success, answer.ExitCode);
        Assert.Equal($"Bearer {key.Value}", Assert.Single(upstream.Requests).Headers["Authorization"]);
        Assert.Equal(connections, proxy.Connections);
        Assert.False(LeakScan.IsIn(key, Encoding.UTF8.GetBytes(proxy.Received)));
    }

    /// <summary>The broker reads the authorities from a file of the system that comes with macOS, and no keychain.</summary>
    [Fact]
    public async Task An_authority_from_the_keychain_of_the_system_does_not_count_for_the_broker()
    {
        await MachineTrust.RequireAsync();
        await using var user = new BrokerSandbox();
        using var authority = new TestCertificateAuthority();
        await using var upstream = await StartAsync(authority);
        var token = user.FileWith(SentinelKey.Create());
        var distrusting = await DefaultHttpClient.RunAsync(upstream.Origin, token, user.Environment);
        Assert.Equal((1, "SecureConnectionError"), (distrusting.ExitCode, distrusting.StandardOutput.Trim()));

        await using var trust = await MachineTrust.AddAsync(authority.CertificatePem);
        var trusting = await DefaultHttpClient.RunAsync(upstream.Origin, token, user.Environment);
        Assert.Equal((0, "200"), (trusting.ExitCode, trusting.StandardOutput.Trim()));
        Assert.Single(upstream.Requests);

        var key = await user.SetUpWithEndpointAsync(upstream.Origin);
        await user.UnlockAsync();
        var answer = await user.AskAsync();

        Assert.Equal(ExitCodes.UpstreamFailed, answer.ExitCode);
        Assert.Contains("upstream_tls_failed", answer.StandardError);
        Assert.Single(upstream.Requests);
        user.AssertNothingLeaked(key);
    }

    private static async Task<FakeUpstream> StartAsync(TestCertificateAuthority authority)
    {
        var upstream = await FakeUpstream.StartAsync(authority.IssueServerCertificate());
        upstream.Respond = _ => SystemOne.Noul();
        return upstream;
    }
}
