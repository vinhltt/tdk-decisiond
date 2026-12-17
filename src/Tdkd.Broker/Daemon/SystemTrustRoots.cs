using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Tdkd.Broker.Daemon;

/// <summary>No certificate authority bundle was found, so no upstream certificate can be checked.</summary>
internal sealed class TrustRootsException(string message) : Exception(message);

/// <summary>
/// The certificate authorities of the operating system, read by this code from a fixed path. OpenSSL's own lookup is not
/// used, because it follows <c>SSL_CERT_FILE</c> and <c>SSL_CERT_DIR</c>, and with them whoever sets those.
/// </summary>
internal static class SystemTrustRoots
{
    /// <summary>Where the distributions keep their bundle; the first file that holds certificates is used.</summary>
    public static IReadOnlyList<string> BundlePaths { get; } =
    [
        "/etc/ssl/certs/ca-certificates.crt",                // Debian, Ubuntu, Arch, Gentoo
        "/etc/pki/tls/certs/ca-bundle.crt",                  // Fedora, RHEL, CentOS
        "/etc/pki/ca-trust/extracted/pem/tls-ca-bundle.pem", // RHEL, CentOS
        "/etc/ssl/ca-bundle.pem",                            // openSUSE
        "/var/lib/ca-certificates/ca-bundle.pem",            // openSUSE
        "/etc/ssl/cert.pem",                                 // Alpine, macOS
    ];

    public static X509Certificate2Collection Load() => Load(BundlePaths);

    /// <exception cref="TrustRootsException">None of the paths holds a certificate.</exception>
    public static X509Certificate2Collection Load(IReadOnlyList<string> paths)
    {
        foreach (var path in paths)
        {
            var roots = new X509Certificate2Collection();
            try
            {
                roots.ImportFromPemFile(path);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or CryptographicException)
            {
                continue;
            }

            if (roots.Count > 0)
            {
                return roots;
            }
        }

        throw new TrustRootsException(
            "No certificate authority bundle was found, so the broker cannot check who it talks to. "
            + $"Install the ca-certificates package; the broker looks in {string.Join(", ", paths)}.");
    }
}
