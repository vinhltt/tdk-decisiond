using System.Runtime.Versioning;
using System.Security.Cryptography.X509Certificates;
using Tdkd.E2E.Tests.Support;
using Tdkd.TestSupport;

namespace Tdkd.E2E.Tests.MacOS;

/// <summary>An authority that every program on this machine trusts, as long as this object exists.</summary>
[SupportedOSPlatform("macos")]
internal sealed class MachineTrust : IAsyncDisposable
{
    private const string Keychain = "/Library/Keychains/System.keychain";

    private readonly TemporaryDirectory _directory = new();
    private readonly string _file;
    private readonly string _thumbprint;

    private MachineTrust(string certificatePem)
    {
        _file = _directory.PathOf("authority.pem");
        File.WriteAllText(_file, certificatePem);
        using var certificate = X509Certificate2.CreateFromPem(certificatePem);
        _thumbprint = certificate.Thumbprint;
    }

    /// <summary>
    /// The system asks on the screen before it trusts a new authority, also when root adds it. The script for the security tests
    /// makes it go without that, on a machine that is thrown away afterwards. Everywhere else the test does not run.
    /// </summary>
    public static async Task RequireAsync()
    {
        var rule = await ProcessRunner.RunAsync(
            "/usr/bin/security", ["authorizationdb", "read", "com.apple.trust-settings.admin"]);
        Requirements.Need(
            rule.StandardOutput.Contains("<string>allow</string>", StringComparison.Ordinal),
            "Needs a machine where an administrator may add an authority without a question on the screen");
        Requirements.Need(
            (await ProcessRunner.RunAsync("/usr/bin/sudo", ["-n", "true"])).ExitCode == 0, "Needs sudo without a password");
    }

    public static async Task<MachineTrust> AddAsync(string certificatePem)
    {
        var trust = new MachineTrust(certificatePem);
        try
        {
            await ChangeAsync("add-trusted-cert", "-d", "-r", "trustRoot", "-k", Keychain, trust._file);
            return trust;
        }
        catch
        {
            trust._directory.Dispose();
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await ChangeAsync("remove-trusted-cert", "-d", _file);
        await ChangeAsync("delete-certificate", "-Z", _thumbprint, Keychain);
        _directory.Dispose();
    }

    private static async Task ChangeAsync(params string[] arguments)
    {
        var result = await ProcessRunner.RunAsync("/usr/bin/sudo", ["-n", "/usr/bin/security", .. arguments]);
        Assert.True(result.ExitCode == 0, $"security {arguments[0]} failed: {result.StandardError}");
    }
}
