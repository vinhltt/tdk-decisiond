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
public sealed class TrustedAuthorityTests : IClassFixture<MachineTrust>
{
    private readonly MachineTrust _trust;

    public TrustedAuthorityTests(MachineTrust trust)
    {
        MacRequirements.System();
        _trust = trust;
    }

    /// <summary>
    /// The endpoint is declared with the same authority, so the broker would accept the certificate of the proxy as well. Only one
    /// thing keeps the key from the proxy, and that is what this shows: the broker does not connect to it.
    /// </summary>
    [Fact]
    public async Task A_proxy_with_a_certificate_that_everybody_trusts_does_not_see_the_key()
    {
        await MachineTrust.RequireAsync();
        await using var user = new BrokerSandbox();
        await using var upstream = await StartAsync();
        await using var proxy = new RecordingProxy(_trust.Authority.IssueServerCertificate());
        await TrustAuthorityAsync(upstream, user);
        var variables = new[] { "HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY" }
            .SelectMany(name => new[] { name, name.ToLowerInvariant() })
            .ToDictionary(name => name, _ => (string?)proxy.Address);

        var before = upstream.Requests.Count;
        var trapped = SentinelKey.Create();
        await DefaultHttpClient.RunAsync(upstream.Origin, user.FileWith(trapped), variables);
        Assert.True(trapped.IsIn(proxy.Received), "The proxy does not see what an ordinary client sends");
        Assert.Empty(upstream.Requests.Skip(before));
        var connections = proxy.Connections;

        var key = await user.SetUpWithEndpointAsync(upstream.Origin, user.FileWith(_trust.Authority.CertificatePem));
        BrokerSandbox.AssertSuccess(await user.TryUnlockAsync([], variables), "unlock");
        var answer = await user.RunClientInAsync(null, ["is", "--question", "Is this a sample?"], variables);

        Assert.Equal(ExitCodes.Success, answer.ExitCode);
        Assert.Equal($"Bearer {key.Value}", Assert.Single(upstream.Requests.Skip(before)).Headers["Authorization"]);
        Assert.Equal(connections, proxy.Connections);
        Assert.False(LeakScan.IsIn(key, Encoding.UTF8.GetBytes(proxy.Received)));
    }

    /// <summary>The broker reads the authorities from a file of the system that comes with macOS, and no keychain.</summary>
    [Fact]
    public async Task An_authority_from_the_keychain_of_the_system_does_not_count_for_the_broker()
    {
        await MachineTrust.RequireAsync();
        await using var user = new BrokerSandbox();
        await using var upstream = await StartAsync();
        await TrustAuthorityAsync(upstream, user);
        Assert.True(await IsTrustedAsync(upstream, user), "An ordinary client does not accept the certificate");
        var before = upstream.Requests.Count;

        var key = await user.SetUpWithEndpointAsync(upstream.Origin);
        await user.UnlockAsync();
        var answer = await user.AskAsync();

        Assert.Equal(ExitCodes.UpstreamFailed, answer.ExitCode);
        Assert.Contains("upstream_tls_failed", answer.StandardError);
        Assert.Equal(before, upstream.Requests.Count);
        user.AssertNothingLeaked(key);
    }

    private Task TrustAuthorityAsync(FakeUpstream upstream, BrokerSandbox user) => _trust.AddAsync(() => IsTrustedAsync(upstream, user));

    private static async Task<bool> IsTrustedAsync(FakeUpstream upstream, BrokerSandbox user)
    {
        var client = await DefaultHttpClient.RunAsync(upstream.Origin, user.FileWith(SentinelKey.Create()), user.Environment);
        var outcome = (client.ExitCode, client.StandardOutput.Trim());
        Assert.Contains(outcome, new[] { (0, "200"), (1, "SecureConnectionError") });
        return client.ExitCode == 0;
    }

    private async Task<FakeUpstream> StartAsync()
    {
        var upstream = await FakeUpstream.StartAsync(_trust.Authority.IssueServerCertificate());
        upstream.Respond = _ => SystemOne.Noul();
        return upstream;
    }
}
