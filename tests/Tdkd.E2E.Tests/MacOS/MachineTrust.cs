using System.Runtime.Versioning;
using System.Security.Cryptography.X509Certificates;
using Tdkd.E2E.Tests.Support;
using Tdkd.TestSupport;
using Tdkd.TestSupport.Upstream;

namespace Tdkd.E2E.Tests.MacOS;

/// <summary>An authority that every program on this machine trusts, until the tests that share it are done.</summary>
/// <remarks>
/// macOS lets root add the first authority without a question, and asks on the screen for a second one. Nobody answers there, so
/// the tests share one.
/// </remarks>
[SupportedOSPlatform("macos")]
public sealed class MachineTrust : IAsyncDisposable
{
    private const string Keychain = "/Library/Keychains/System.keychain";
    private const string ConsentVariable = "TDKD_TRUST_TESTS";

    private readonly TemporaryDirectory _directory = new();
    private bool _isAdded;

    internal TestCertificateAuthority Authority { get; } = new();

    /// <summary>
    /// It changes what the whole machine trusts, which is acceptable only where the machine is thrown away afterwards. The script
    /// for the security tests says so, and no other step of a CI job does, because the authority can be added only once.
    /// </summary>
    public static async Task RequireAsync()
    {
        Requirements.Need(
            Environment.GetEnvironmentVariable(ConsentVariable) == "1",
            $"Makes the whole machine trust an authority, so it runs only on a machine that is thrown away ({ConsentVariable}=1)");
        Requirements.Need(
            (await ProcessRunner.RunAsync("/usr/bin/sudo", ["-n", "true"])).ExitCode == 0, "Needs sudo without a password");
    }

    /// <param name="isTrusted">Whether an ordinary client of this machine accepts a certificate of the authority.</param>
    public async Task AddAsync(Func<Task<bool>> isTrusted)
    {
        if (_isAdded)
        {
            return;
        }

        Assert.False(await isTrusted(), "The machine trusted the authority before it was added");
        var file = _directory.PathOf("authority.pem");
        await File.WriteAllTextAsync(file, Authority.CertificatePem, TestContext.Current.CancellationToken);
        _isAdded = true;
        await ChangeAsync("add-trusted-cert", "-d", "-r", "trustRoot", "-k", Keychain, file);
        Assert.True(await isTrusted(), "The machine does not trust the authority that was added");
    }

    /// <summary>
    /// Deletes the certificate, and with it nobody can trust it any more. The other way, which takes the trust back, asks on the
    /// screen.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        if (_isAdded)
        {
            using var certificate = X509Certificate2.CreateFromPem(Authority.CertificatePem);
            await ChangeAsync("delete-certificate", "-Z", certificate.Thumbprint, Keychain);
        }

        Authority.Dispose();
        _directory.Dispose();
    }

    private static async Task ChangeAsync(params string[] arguments)
    {
        var result = await ProcessRunner.RunAsync("/usr/bin/sudo", ["-n", "/usr/bin/security", .. arguments]);
        Assert.True(result.ExitCode == 0, $"security {arguments[0]} failed: {result.StandardError}");
    }
}
