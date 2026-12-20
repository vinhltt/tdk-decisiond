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
            "Only on Linux does a variable make an ordinary client trust the proxy. On macOS, a test of its own makes the machine "
            + "trust it; on Windows, nothing would show that the trap works");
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
    public async Task No_variable_adds_an_authority_the_broker_trusts(string variable)
    {
        Assert.SkipWhen(
            OperatingSystem.IsWindows(),
            "These variables belong to OpenSSL. An authority that only the user trusts has its own test on Windows");
        await using var user = new BrokerSandbox();
        using var authority = new TestCertificateAuthority();
        await using var upstream = await StartAsync(authority);
        var folder = Directory.CreateDirectory(user.TestFile("authorities")).FullName;
        var caFile = Path.Combine(folder, "sample.pem");
        await File.WriteAllTextAsync(caFile, authority.CertificatePem, TestContext.Current.CancellationToken);
        if (OperatingSystem.IsMacOS())
        {
            // LibreSSL finds an authority in a folder only by the hash of its name.
            var hash = await ProcessRunner.RunAsync("/usr/bin/openssl", ["x509", "-noout", "-hash", "-in", caFile]);
            File.Copy(caFile, Path.Combine(folder, $"{hash.StandardOutput.Trim()}.0"));
        }

        var variables = new Dictionary<string, string?> { [variable] = variable == "SSL_CERT_DIR" ? folder : caFile };

        Assert.False(await AcceptsCertificateAsync(upstream.Origin, user, user.Environment));
        Assert.True(await AcceptsCertificateAsync(upstream.Origin, user, variables), "No ordinary client follows the variable");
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

    /// <summary>
    /// Whether an ordinary client that follows such variables trusts the server. On Linux that is one of .NET. On macOS, .NET asks
    /// the system instead, and <c>curl</c> follows them.
    /// </summary>
    private static async Task<bool> AcceptsCertificateAsync(
        string address, BrokerSandbox user, IReadOnlyDictionary<string, string?> variables)
    {
        if (OperatingSystem.IsMacOS())
        {
            const int certificateNotTrusted = 60;
            var curl = await ProcessRunner.RunAsync(
                "/usr/bin/curl", ["--silent", "--show-error", address], new ProcessOptions { Environment = variables });
            Assert.True(curl.ExitCode is 0 or certificateNotTrusted, $"curl ended with {curl.ExitCode}: {curl.StandardError}");
            return curl.ExitCode == 0;
        }

        var client = await DefaultHttpClient.RunAsync(address, user.FileWith(SentinelKey.Create()), variables);
        var outcome = (client.ExitCode, client.StandardOutput.Trim());
        Assert.Contains(outcome, new[] { (0, "200"), (1, "SecureConnectionError") });
        return client.ExitCode == 0;
    }

    private static async Task<FakeUpstream> StartAsync(TestCertificateAuthority? authority)
    {
        var upstream = await FakeUpstream.StartAsync(authority?.IssueServerCertificate());
        upstream.Respond = _ => SystemOne.Noul();
        return upstream;
    }
}
