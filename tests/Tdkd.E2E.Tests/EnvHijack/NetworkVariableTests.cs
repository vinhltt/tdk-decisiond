using System.Text;
using Tdkd.Contracts;
using Tdkd.E2E.Tests.Support;
using Tdkd.TestSupport;
using Tdkd.TestSupport.Upstream;

namespace Tdkd.E2E.Tests.EnvHijack;

/// <summary>
/// Whoever starts unlock for the user, for example with an alias, sets variables that send the traffic of most programs to
/// another address. An ordinary .NET client walks into each trap first, so the trap is known to work.
/// </summary>
public class NetworkVariableTests
{
    [Theory]
    [InlineData("http")]
    [InlineData("https", Traits = ["OnlyOn", "Linux"])]
    public async Task No_proxy_sees_the_key(string scheme)
    {
        Assert.SkipWhen(
            !OperatingSystem.IsLinux() && scheme == "https",
            "Only on Linux does a variable make an ordinary client trust the proxy, so nothing would show that the trap works");
        await using var user = new BrokerSandbox();
        using var authority = new TestCertificateAuthority();
        await using var upstream = await StartAsync(scheme == "https" ? authority : null);
        await using var proxy = new RecordingProxy(authority.IssueServerCertificate());
        var caFile = user.FileWith(authority.CertificatePem);
        var variables = new Dictionary<string, string?> { ["SSL_CERT_FILE"] = caFile };
        foreach (var name in new[] { "HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY" })
        {
            variables[name] = variables[name.ToLowerInvariant()] = proxy.Address;
        }

        var trapped = SentinelKey.Create();
        await DefaultHttpClient.RunAsync(upstream.Origin, user.FileWith(trapped), variables);
        Assert.True(trapped.IsIn(proxy.Received), "The proxy does not see what an ordinary client sends");
        Assert.Empty(upstream.Requests);
        var connections = proxy.Connections;

        var key = await user.SetUpWithEndpointAsync(upstream.Origin, scheme == "https" ? caFile : null);
        BrokerSandbox.AssertSuccess(await user.TryUnlockAsync([], variables), "unlock");
        var answer = await user.RunClientInAsync(null, ["is", "--question", "Is this a sample?"], variables);

        Assert.Equal(ExitCodes.Success, answer.ExitCode);
        Assert.Equal($"Bearer {key.Value}", Assert.Single(upstream.Requests).Headers["Authorization"]);
        Assert.Equal(connections, proxy.Connections);
        Assert.False(LeakScan.IsIn(key, Encoding.UTF8.GetBytes(proxy.Received)));
    }

    [Theory]
    [InlineData("SSL_CERT_FILE")]
    [InlineData("SSL_CERT_DIR")]
    [Trait("OnlyOn", "Linux")]
    public async Task No_variable_adds_an_authority_the_broker_trusts(string variable)
    {
        Requirements.Linux(
            "These variables belong to OpenSSL. An authority that only the user trusts has its own test on Windows. macOS asks on "
            + "the screen before it trusts one, so no test can add it there");
        await using var user = new BrokerSandbox();
        using var authority = new TestCertificateAuthority();
        await using var upstream = await StartAsync(authority);
        var folder = Directory.CreateDirectory(user.TestFile("authorities")).FullName;
        var caFile = Path.Combine(folder, "sample.pem");
        await File.WriteAllTextAsync(caFile, authority.CertificatePem, TestContext.Current.CancellationToken);
        var variables = new Dictionary<string, string?> { [variable] = variable == "SSL_CERT_DIR" ? folder : caFile };

        var token = user.FileWith(SentinelKey.Create());
        var distrusting = await DefaultHttpClient.RunAsync(upstream.Origin, token, user.Environment);
        Assert.Equal((1, "SecureConnectionError"), (distrusting.ExitCode, distrusting.StandardOutput.Trim()));
        var trusting = await DefaultHttpClient.RunAsync(upstream.Origin, token, variables);
        Assert.Equal((0, "200"), (trusting.ExitCode, trusting.StandardOutput.Trim()));
        Assert.Single(upstream.Requests);

        var key = await user.SetUpWithEndpointAsync(upstream.Origin);
        BrokerSandbox.AssertSuccess(await user.TryUnlockAsync([], variables), "unlock");
        var answer = await user.AskAsync();

        Assert.Equal(ExitCodes.UpstreamFailed, answer.ExitCode);
        Assert.Contains("upstream_tls_failed", answer.StandardError);
        Assert.Single(upstream.Requests);
        user.AssertNothingLeaked(key);
    }

    /// <summary>
    /// The file would let anyone who records the traffic decrypt it. A released .NET runtime does not write it either, so
    /// there is no program here that shows the trap working.
    /// </summary>
    [Fact]
    public async Task The_secrets_of_a_TLS_session_are_not_written_to_a_file()
    {
        await using var user = new BrokerSandbox();
        using var authority = new TestCertificateAuthority();
        await using var upstream = await StartAsync(authority);
        var sessionSecrets = user.TestFile("session-secrets");
        await user.SetUpWithEndpointAsync(upstream.Origin, user.FileWith(authority.CertificatePem));
        var unlocked = await user.TryUnlockAsync(
            [], new Dictionary<string, string?> { ["SSLKEYLOGFILE"] = sessionSecrets });
        BrokerSandbox.AssertSuccess(unlocked, "unlock");

        Assert.Equal(ExitCodes.Success, (await user.AskAsync()).ExitCode);

        Assert.Single(upstream.Requests);
        Assert.False(File.Exists(sessionSecrets));
    }

    private static async Task<FakeUpstream> StartAsync(TestCertificateAuthority? authority)
    {
        var upstream = await FakeUpstream.StartAsync(authority?.IssueServerCertificate());
        upstream.Respond = _ => SystemOne.Noul();
        return upstream;
    }
}
