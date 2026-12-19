using Tdkd.Contracts;
using Tdkd.E2E.Tests.Support;
using Tdkd.TestSupport.Upstream;

namespace Tdkd.E2E.Tests.CustomEndpoint;

/// <summary>An endpoint that the user declared, served over TLS with a certificate of a private authority.</summary>
public class CustomEndpointTests
{
    [Fact]
    public async Task The_authority_is_kept_in_the_vault_and_not_read_from_the_file_again()
    {
        using var authority = new TestCertificateAuthority();
        using var otherAuthority = new TestCertificateAuthority();
        await using var upstream = await StartAsync(authority);
        await using var user = new BrokerSandbox();
        var caFile = user.UserFile("ca.pem");
        await File.WriteAllTextAsync(caFile, authority.CertificatePem, TestContext.Current.CancellationToken);
        var key = await user.SetUpWithEndpointAsync(upstream.Origin, caFile);

        await File.WriteAllTextAsync(caFile, otherAuthority.CertificatePem, TestContext.Current.CancellationToken);
        await user.UnlockAsync();
        File.Delete(caFile);

        Assert.Equal(ExitCodes.Success, (await user.AskAsync()).ExitCode);
        Assert.Equal($"Bearer {key.Value}", Assert.Single(upstream.Requests).Headers["Authorization"]);
    }

    [Fact]
    public async Task Only_the_stored_authority_is_trusted()
    {
        using var authority = new TestCertificateAuthority();
        using var otherAuthority = new TestCertificateAuthority();
        await using var upstream = await StartAsync(authority);
        await using var user = new BrokerSandbox();
        var caFile = user.UserFile("ca.pem");
        await File.WriteAllTextAsync(caFile, otherAuthority.CertificatePem, TestContext.Current.CancellationToken);
        var key = await user.SetUpWithEndpointAsync(upstream.Origin, caFile);
        var systemKey = await user.AddEndpointAsync(BrokerSandbox.Profile, "sample-system", upstream.Origin);
        await user.UnlockAsync();

        var withOther = await user.AskAsync();
        var withSystem = await user.AskAsync("--provider", "sample-system");

        Assert.Equal((ExitCodes.UpstreamFailed, ExitCodes.UpstreamFailed), (withOther.ExitCode, withSystem.ExitCode));
        Assert.Contains("upstream_tls_failed", withOther.StandardError);
        Assert.Contains("upstream_tls_failed", withSystem.StandardError);
        Assert.Empty(upstream.Requests);
        user.AssertNothingLeaked(key, systemKey);
    }

    [Fact]
    public async Task A_header_other_than_Authorization_carries_the_bare_key()
    {
        await using var upstream = await SystemOne.StartAsync();
        await using var user = new BrokerSandbox();
        await user.SetUpAsync();
        await user.AddProfileAsync(BrokerSandbox.Profile);
        var key = await user.AddEndpointAsync(
            BrokerSandbox.Profile, BrokerSandbox.Endpoint, upstream.Origin, header: "x-api-key");
        await user.UnlockAsync();

        Assert.Equal(ExitCodes.Success, (await user.AskAsync()).ExitCode);

        var headers = Assert.Single(upstream.Requests).Headers;
        Assert.Equal(key.Value, headers["x-api-key"]);
        Assert.DoesNotContain("Authorization", headers.Keys);
    }

    [Theory]
    [InlineData("openai-decisions", "/v1/decisions",
        """{"model":"sample","answers":[{"name":"answer","type":"predicate","probability":0.9}],"usage":{"input_tokens":12}}""")]
    [InlineData("gemini-decisions", "/v1beta/decisions",
        """{"answers":{"answer":{"type":"noul","noul":0.9}},"usage":{"total_input_tokens":12}}""")]
    public async Task The_other_formats_use_their_own_path_and_token_count(string format, string path, string response)
    {
        await using var upstream = await FakeUpstream.StartAsync();
        upstream.Respond = _ => new FakeResponse(200, response);
        await using var user = new BrokerSandbox();
        await user.SetUpAsync();
        await user.AddProfileAsync(BrokerSandbox.Profile);
        await user.AddEndpointAsync(BrokerSandbox.Profile, BrokerSandbox.Endpoint, upstream.Origin, format: format);
        await user.UnlockAsync();

        var answer = await user.AskAsync();

        Assert.Equal(ExitCodes.Success, answer.ExitCode);
        Assert.Contains("\"p\":0.9", answer.StandardOutput);
        Assert.Equal(path, Assert.Single(upstream.Requests).Target);
        using var connection = user.Connect();
        Assert.Equal(12, (await connection.GetStatusAsync()).Profiles[0].Bindings[0].Budget.InputTokensUsed);
    }

    private static async Task<FakeUpstream> StartAsync(TestCertificateAuthority authority)
    {
        var upstream = await FakeUpstream.StartAsync(authority.IssueServerCertificate());
        upstream.Respond = _ => SystemOne.Noul();
        return upstream;
    }
}
