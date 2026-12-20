using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Tdkd.Vault;

namespace Tdkd.Broker.Daemon;

/// <summary>
/// One HTTP client per unlocked binding. Each talks to exactly one origin, trusts a fixed set of authorities, and ignores
/// proxies, redirects and cookies, so nothing in the environment or in an upstream's answer can send a key elsewhere.
/// </summary>
internal sealed class UpstreamClients : IDisposable
{
    private readonly Dictionary<BudgetKey, HttpMessageInvoker> _clients = [];

    /// <param name="systemRoots">Loads the system's authorities; called at most once, and only when a binding needs them.</param>
    /// <exception cref="TrustRootsException">A binding needs the system's authorities and there are none.</exception>
    /// <exception cref="VaultException">The certificate stored for an endpoint cannot be read.</exception>
    public UpstreamClients(RouteTable table, Func<X509Certificate2Collection> systemRoots, ForwardLimits limits)
    {
        var system = new Lazy<X509Certificate2Collection>(systemRoots);
        try
        {
            foreach (var binding in table.Bindings)
            {
                _clients.Add(binding.Id, Create(binding, system, limits));
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public HttpMessageInvoker For(BudgetKey binding) => _clients[binding];

    public void Dispose()
    {
        foreach (var client in _clients.Values)
        {
            client.Dispose();
        }

        _clients.Clear();
    }

    private static HttpMessageInvoker Create(
        UnlockedBinding binding, Lazy<X509Certificate2Collection> systemRoots, ForwardLimits limits)
    {
        var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            UseCookies = false,
            ConnectTimeout = limits.UpstreamTimeout,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        };

        if (binding.Origin.Uri.Scheme == Uri.UriSchemeHttps)
        {
            // Nothing is fetched to check a certificate, neither a revocation list nor a missing intermediate certificate. The
            // certificate itself names the address for that, so any server, or anyone on the way to it, could make the process
            // that holds the keys connect to an address of their choice.
            var policy = new X509ChainPolicy
            {
                TrustMode = X509ChainTrustMode.CustomRootTrust,
                RevocationMode = X509RevocationMode.NoCheck,
                DisableCertificateDownloads = true,
            };
            policy.CustomTrustStore.AddRange(
                binding.CaCertificatePem is null ? systemRoots.Value : ReadAuthority(binding));
            handler.SslOptions = new SslClientAuthenticationOptions { CertificateChainPolicy = policy };
        }

        return new HttpMessageInvoker(new OriginGuard(binding.Origin.Uri, handler), disposeHandler: true);
    }

    private static X509Certificate2Collection ReadAuthority(UnlockedBinding binding)
    {
        var authorities = new X509Certificate2Collection();
        try
        {
            authorities.ImportFromPem(binding.CaCertificatePem);
        }
        catch (CryptographicException exception)
        {
            throw Unreadable(binding, exception);
        }

        return authorities.Count > 0 ? authorities : throw Unreadable(binding, null);
    }

    private static VaultException Unreadable(UnlockedBinding binding, Exception? cause) => new(
        VaultError.Corrupted,
        $"The certificate stored for endpoint {binding.Name} of profile {binding.Id.Profile} cannot be read",
        cause);

    /// <summary>Refuses every request that is not for the client's own scheme, host and port.</summary>
    private sealed class OriginGuard(Uri origin, HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var target = request.RequestUri;
            if (target is null || target.Scheme != origin.Scheme || target.Port != origin.Port
                || !string.Equals(target.IdnHost, origin.IdnHost, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("The request is not for the origin this client is bound to");
            }

            return base.SendAsync(request, cancellationToken);
        }
    }
}
