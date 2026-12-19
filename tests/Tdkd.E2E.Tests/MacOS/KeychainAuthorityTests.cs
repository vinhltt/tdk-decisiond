using Tdkd.Contracts;
using Tdkd.E2E.Tests.Support;
using Tdkd.TestSupport;
using Tdkd.TestSupport.Upstream;

namespace Tdkd.E2E.Tests.MacOS;

/// <summary>
/// Whoever gets an authority into a keychain can read the traffic of ordinary programs. The broker trusts only the authorities
/// that came with the system, so nothing that was added later counts.
/// </summary>
[Trait("Category", "NeedsAdministrator")]
public class KeychainAuthorityTests
{
    public KeychainAuthorityTests() => MacRequirements.System();

    [Fact]
    public async Task An_authority_that_was_added_to_the_keychain_does_not_count()
    {
        Requirements.Need((await SudoAsync("true")).ExitCode == 0, "Needs sudo without a password");
        await using var user = new BrokerSandbox();
        using var authority = new TestCertificateAuthority();
        await using var upstream = await FakeUpstream.StartAsync(authority.IssueServerCertificate());
        upstream.Respond = _ => SystemOne.Noul();
        var certificate = user.FileWith(authority.CertificatePem);
        var token = user.FileWith(SentinelKey.Create());
        var key = await user.SetUpWithEndpointAsync(upstream.Origin);
        await user.UnlockAsync();

        Assert.Equal("SecureConnectionError", await AskAsOrdinaryProgramAsync());
        await AddAsync(certificate);
        try
        {
            Assert.Equal("200", await AskAsOrdinaryProgramAsync());
            Assert.Single(upstream.Requests);

            var answer = await user.AskAsync();

            Assert.Equal(ExitCodes.UpstreamFailed, answer.ExitCode);
            Assert.Contains("upstream_tls_failed", answer.StandardError);
            Assert.Single(upstream.Requests);
            user.AssertNothingLeaked(key);
        }
        finally
        {
            await SudoAsync("security", "remove-trusted-cert", "-d", certificate);
        }

        async Task<string> AskAsOrdinaryProgramAsync() =>
            (await DefaultHttpClient.RunAsync(upstream.Origin, token, user.Environment)).StandardOutput.Trim();
    }

    private static async Task AddAsync(string certificate)
    {
        var added = await SudoAsync(
            "security", "add-trusted-cert", "-d", "-r", "trustRoot", "-k", "/Library/Keychains/System.keychain", certificate);
        Assert.True(added.ExitCode == 0, added.StandardError);
    }

    private static Task<ProcessResult> SudoAsync(params string[] command) => ProcessRunner.RunAsync("sudo", ["-n", .. command]);
}
