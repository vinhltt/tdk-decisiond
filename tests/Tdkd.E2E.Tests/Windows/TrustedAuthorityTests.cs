using System.Runtime.Versioning;
using System.Text;
using Tdkd.Contracts;
using Tdkd.E2E.Tests.Support;
using Tdkd.TestSupport;
using Tdkd.TestSupport.Upstream;

namespace Tdkd.E2E.Tests.Windows;

/// <summary>Who can read the traffic of the broker with a certificate of their own, and who cannot.</summary>
[SupportedOSPlatform("windows")]
public sealed class TrustedAuthorityTests
{
    public TrustedAuthorityTests() => Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only");

    /// <summary>
    /// An administrator made the whole machine trust an authority, as companies do to read the traffic of their computers. The
    /// broker trusts it as well, so only one thing keeps the key from the proxy: the broker does not connect to it.
    /// </summary>
    [Fact]
    [Trait("Category", "NeedsAdministrator")]
    public async Task A_proxy_with_a_certificate_that_everybody_trusts_does_not_see_the_key()
    {
        MachineTrust.Require();
        await using var user = new BrokerSandbox();
        using var authority = new TestCertificateAuthority();
        await using var upstream = await StartAsync(authority);
        await using var proxy = new RecordingProxy(authority.IssueServerCertificate());
        using var trust = new MachineTrust(authority.CertificatePem);

        // Names of variables are the same here whatever the case of their letters.
        var variables = new[] { "HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY" }
            .ToDictionary(name => name, _ => (string?)proxy.Address);

        var trapped = SentinelKey.Create();
        await DefaultHttpClient.RunAsync(upstream.Origin, user.FileWith(trapped), variables);
        Assert.True(trapped.IsIn(proxy.Received), "The proxy does not see what an ordinary client sends");
        Assert.Empty(upstream.Requests);
        var connections = proxy.Connections;

        var key = await user.SetUpWithEndpointAsync(upstream.Origin);
        BrokerSandbox.AssertSuccess(await user.TryUnlockAsync([], variables), "unlock");
        var answer = await user.RunClientInAsync(null, ["is", "--question", "Is this a sample?"], variables);

        Assert.Equal(ExitCodes.Success, answer.ExitCode);
        Assert.Equal($"Bearer {key.Value}", Assert.Single(upstream.Requests).Headers["Authorization"]);
        Assert.Equal(connections, proxy.Connections);
        Assert.False(LeakScan.IsIn(key, Encoding.UTF8.GetBytes(proxy.Received)));
    }

    /// <summary>These variables belong to OpenSSL. No .NET program follows them on Windows, so its own program shows the trap.</summary>
    [Theory]
    [InlineData("SSL_CERT_FILE")]
    [InlineData("SSL_CERT_DIR")]
    public async Task No_variable_adds_an_authority_the_broker_trusts(string variable)
    {
        var openssl = Requirements.Program("openssl");
        await using var user = new BrokerSandbox();
        using var authority = new TestCertificateAuthority();
        await using var upstream = await StartAsync(authority);
        var folder = Directory.CreateDirectory(user.TestFile("authorities")).FullName;
        var caFile = Path.Combine(folder, "sample.pem");
        await File.WriteAllTextAsync(caFile, authority.CertificatePem, TestContext.Current.CancellationToken);

        // In a folder, OpenSSL finds an authority only by the hash of its name.
        var hash = await ProcessRunner.RunAsync(openssl, ["x509", "-noout", "-hash", "-in", caFile]);
        Assert.Equal(0, hash.ExitCode);
        File.Copy(caFile, Path.Combine(folder, $"{hash.StandardOutput.Trim()}.0"));
        var variables = new Dictionary<string, string?> { [variable] = variable == "SSL_CERT_DIR" ? folder : caFile };
        Assert.False(await OpenSslTrustsAsync(openssl, upstream.Origin, user.Environment));
        Assert.True(await OpenSslTrustsAsync(openssl, upstream.Origin, variables), "The variable does nothing at all");

        var key = await user.SetUpWithEndpointAsync(upstream.Origin);
        BrokerSandbox.AssertSuccess(await user.TryUnlockAsync([], variables), "unlock");
        var answer = await user.AskAsync();

        Assert.Equal(ExitCodes.UpstreamFailed, answer.ExitCode);
        Assert.Contains("upstream_tls_failed", answer.StandardError);
        Assert.Empty(upstream.Requests);
        user.AssertNothingLeaked(key);
    }

    private static async Task<bool> OpenSslTrustsAsync(
        string openssl, string origin, IReadOnlyDictionary<string, string?> variables)
    {
        var result = await ProcessRunner.RunAsync(
            openssl, ["s_client", "-brief", "-verify_return_error", "-connect", new Uri(origin).Authority],
            new ProcessOptions { Environment = variables, StandardInput = "Q\n" }); // quit
        var printed = result.StandardOutput + result.StandardError;
        var isTrusted = printed.Contains("Verification: OK", StringComparison.Ordinal);
        Assert.True(
            isTrusted || printed.Contains("certificate verify failed", StringComparison.Ordinal), $"openssl printed: {printed}");
        return isTrusted;
    }

    private static async Task<FakeUpstream> StartAsync(TestCertificateAuthority authority)
    {
        var upstream = await FakeUpstream.StartAsync(authority.IssueServerCertificate());
        upstream.Respond = _ => SystemOne.Noul();
        return upstream;
    }
}
