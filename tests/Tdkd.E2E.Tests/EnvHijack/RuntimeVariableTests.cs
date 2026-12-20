using Tdkd.Contracts;
using Tdkd.E2E.Tests.Support;
using Tdkd.TestSupport;
using Tdkd.TestSupport.Upstream;

namespace Tdkd.E2E.Tests.EnvHijack;

/// <summary>Variables that configure the .NET runtime and OpenSSL inside the broker.</summary>
public class RuntimeVariableTests
{
    /// <summary>Refuses every algorithm, because the module that this setting asks for is not there.</summary>
    private const string CrippledOpenSsl = """
        openssl_conf = sample_conf
        [sample_conf]
        alg_section = evp_properties
        [evp_properties]
        default_properties = fips=yes
        """;

    [Theory]
    [InlineData("DOTNET_GCHeapHardLimit")]
    [InlineData("OPENSSL_CONF", Traits = ["OnlyOn", "Linux"])]
    public async Task A_variable_that_stops_an_unprotected_broker_has_no_effect(string variable)
    {
        Assert.SkipWhen(
            OperatingSystem.IsWindows(),
            "Such a variable can stop the launcher, which holds no key. That none reaches the broker has its own test");
        Assert.SkipWhen(OperatingSystem.IsMacOS() && variable == "OPENSSL_CONF", "The broker of macOS contains no OpenSSL");
        Assert.False(await ServesAsync(PublishedBinaries.UnprotectedBroker, variable), "The variable does nothing at all");

        Assert.True(await ServesAsync(PublishedBinaries.Broker, variable));
    }

    [Theory]
    [InlineData("LD_LIBRARY_PATH")]
    [InlineData("LD_AUDIT")]
    [InlineData("DYLD_INSERT_LIBRARIES")]
    [InlineData("DOTNET_gcServer")]
    [InlineData("COMPlus_gcServer")]
    [InlineData("OPENSSL_CONF")]
    [InlineData("OPENSSL_MODULES")]
    [InlineData("SSL_CERT_FILE")]
    [InlineData("SSL_CERT_DIR")]
    [InlineData("SSLKEYLOGFILE")]
    [InlineData("HTTP_PROXY")]
    [InlineData("https_proxy")]
    [InlineData("ALL_PROXY")]
    [InlineData("XDG_RUNTIME_DIR")]
    public async Task No_key_is_taken_from_a_variable_that_the_broker_would_have_to_keep(string variable)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "On Windows, no key comes from a variable, which has its own test");
        await using var user = new BrokerSandbox();
        var key = SentinelKey.Create();

        var result = await user.RunBrokerAsync(
            ["unlock", "--key-env", variable], [], new Dictionary<string, string?> { [variable] = key.Value });

        Assert.Equal(ExitCodes.UnsafeEnvironment, result.ExitCode);
        Assert.Contains("--key-env names a variable no key may come from", result.StandardError);
        user.AssertNothingLeaked(key);
    }

    private static async Task<bool> ServesAsync(string broker, string variable)
    {
        using var authority = new TestCertificateAuthority();
        await using var upstream = await FakeUpstream.StartAsync(authority.IssueServerCertificate());
        upstream.Respond = _ => SystemOne.Noul();
        await using var user = new BrokerSandbox(broker);
        await user.SetUpWithEndpointAsync(upstream.Origin, user.FileWith(authority.CertificatePem));
        var value = variable == "OPENSSL_CONF" ? user.FileWith(CrippledOpenSsl) : "100000"; // one megabyte, in hexadecimal

        var unlocked = await user.TryUnlockAsync([], new Dictionary<string, string?> { [variable] = value });
        return unlocked.ExitCode == ExitCodes.Success && (await user.AskAsync()).ExitCode == ExitCodes.Success;
    }
}
