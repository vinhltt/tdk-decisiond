using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Tdkd.Client.Update;

/// <summary>
/// The certificate authorities of a Linux system, read from the places where distributions keep them. The static program
/// carries its own OpenSSL, which looks only where the build machine had them and follows <c>SSL_CERT_FILE</c>.
/// </summary>
internal static class SystemAuthorities
{
    private static readonly string[] BundlePaths =
    [
        "/etc/ssl/certs/ca-certificates.crt",                // Debian, Ubuntu, Arch, Gentoo
        "/etc/pki/tls/certs/ca-bundle.crt",                  // Fedora, RHEL, CentOS
        "/etc/pki/ca-trust/extracted/pem/tls-ca-bundle.pem", // RHEL, CentOS
        "/etc/ssl/ca-bundle.pem",                            // openSUSE
        "/var/lib/ca-certificates/ca-bundle.pem",            // openSUSE
        "/etc/ssl/cert.pem",                                 // Alpine
    ];

    /// <summary>Returns an empty collection when no file holds a certificate; then no server is trusted.</summary>
    public static X509Certificate2Collection Load()
    {
        foreach (var path in BundlePaths)
        {
            var authorities = new X509Certificate2Collection();
            try
            {
                authorities.ImportFromPemFile(path);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or CryptographicException)
            {
                continue;
            }

            if (authorities.Count > 0)
            {
                return authorities;
            }
        }

        return [];
    }
}
