using System.Runtime.Versioning;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Win32;
using Tdkd.Broker.Daemon;
using Tdkd.TestSupport;
using Tdkd.TestSupport.Upstream;

namespace Tdkd.Broker.Tests.Daemon;

public class SystemTrustRootsTests
{
    [Fact]
    public void The_first_path_that_holds_certificates_is_used()
    {
        using var directory = new TemporaryDirectory();
        using var first = new TestCertificateAuthority();
        using var second = new TestCertificateAuthority();
        File.WriteAllText(directory.PathOf("empty.pem"), "");
        File.WriteAllText(directory.PathOf("broken.pem"), "-----BEGIN CERTIFICATE-----\nsample\n-----END CERTIFICATE-----\n");
        File.WriteAllText(directory.PathOf("first.pem"), first.CertificatePem + "\n" + second.CertificatePem);
        File.WriteAllText(directory.PathOf("second.pem"), second.CertificatePem);

        var roots = SystemTrustRoots.Load(
        [
            directory.PathOf("missing.pem"), directory.PathOf("empty.pem"), directory.PathOf("broken.pem"),
            directory.PathOf("first.pem"), directory.PathOf("second.pem"),
        ]);

        Assert.Equal(2, roots.Count);
    }

    [Fact]
    public void Without_any_bundle_the_failure_names_the_paths()
    {
        var exception = Assert.Throws<TrustRootsException>(() => SystemTrustRoots.Load(["/nonexistent/a.pem", "/nonexistent/b.pem"]));

        Assert.Contains("/nonexistent/a.pem, /nonexistent/b.pem", exception.Message);
    }

    [Fact]
    public void The_paths_are_fixed_and_absolute()
    {
        Assert.NotEmpty(SystemTrustRoots.BundlePaths);
        Assert.All(SystemTrustRoots.BundlePaths, path => Assert.StartsWith("/", path));
        Assert.Contains("/etc/ssl/certs/ca-certificates.crt", SystemTrustRoots.BundlePaths);
        Assert.Contains("/etc/pki/tls/certs/ca-bundle.crt", SystemTrustRoots.BundlePaths);
        Assert.Contains("/etc/ssl/cert.pem", SystemTrustRoots.BundlePaths);
    }

    [Fact]
    public void This_machine_has_a_bundle_at_one_of_the_paths()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "The paths are those of Linux distributions");
        Assert.SkipUnless(SystemTrustRoots.BundlePaths.Any(File.Exists), "No certificate bundle is installed");

        Assert.NotEmpty(SystemTrustRoots.Load());
    }

    /// <summary>
    /// A program of the user can add an authority for that user, and answer the question of Windows about it by itself.
    /// </summary>
    [Fact]
    [SupportedOSPlatform("windows")]
    public void On_Windows_an_authority_that_only_the_user_trusts_is_not_used()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only");
        Assert.SkipUnless(
            Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true", "Changes the certificates of the user, so it runs only on a CI runner");
        using var authority = new TestCertificateAuthority();
        using var certificate = X509Certificate2.CreateFromPem(authority.CertificatePem);
        using var planted = PlantedRoot.Create(certificate);

        var roots = SystemTrustRoots.Load();

        Assert.NotEmpty(roots);
        Assert.Contains(certificate.Thumbprint, ThumbprintsIn(StoreLocation.CurrentUser));
        Assert.DoesNotContain(certificate.Thumbprint, roots.Select(root => root.Thumbprint));
        Assert.Equal(ThumbprintsIn(StoreLocation.LocalMachine).Order(), roots.Select(root => root.Thumbprint).Order());
    }

    private static IReadOnlyList<string> ThumbprintsIn(StoreLocation location)
    {
        using var store = new X509Store(StoreName.Root, location);
        store.Open(OpenFlags.ReadOnly);
        return [.. store.Certificates.Select(root => root.Thumbprint)];
    }

    /// <summary>
    /// An authority in the root store of the user. It is written where the policies of the user belong, because the usual way
    /// opens a dialog.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private sealed class PlantedRoot(string key) : IDisposable
    {
        private const string Stores = @"Software\Microsoft\SystemCertificates";
        private const string Policies = @"Software\Policies\Microsoft\SystemCertificates";

        public static PlantedRoot Create(X509Certificate2 certificate)
        {
            // Another store of the user takes a certificate without a question and shows the form in which it is kept.
            using var other = new X509Store(StoreName.TrustedPeople, StoreLocation.CurrentUser);
            other.Open(OpenFlags.ReadWrite);
            other.Add(certificate);
            using var source = Registry.CurrentUser.OpenSubKey($@"{Stores}\TrustedPeople\Certificates\{certificate.Thumbprint}")!;
            var root = new PlantedRoot($@"{Policies}\Root\Certificates\{certificate.Thumbprint}");
            using var target = Registry.CurrentUser.CreateSubKey(root.Key);
            target.SetValue("Blob", source.GetValue("Blob")!, RegistryValueKind.Binary);
            other.Remove(certificate);
            return root;
        }

        private string Key { get; } = key;

        public void Dispose() => Registry.CurrentUser.DeleteSubKey(Key, throwOnMissingSubKey: false);
    }
}
