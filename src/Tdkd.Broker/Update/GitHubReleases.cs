using System.Net;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using Tdkd.Broker.Commands;
using Tdkd.Broker.Daemon;
using Tdkd.Contracts;
using Tdkd.Contracts.Release;

namespace Tdkd.Broker.Update;

/// <summary>
/// The releases of this project on GitHub. The address is a constant, and redirects are followed only to the hosts GitHub
/// keeps release files on, so neither a setting nor an answer can send the download elsewhere.
/// </summary>
internal sealed class GitHubReleases : IReleaseSource, IDisposable
{
    private const string Releases = "https://github.com/vinhltt/tdk-decisiond/releases";
    private const int MaxRedirects = 5;

    private static readonly string[] Hosts =
        ["github.com", "release-assets.githubusercontent.com", "objects.githubusercontent.com"];

    // Long enough for a program on a slow line; the user can stop the command at any time.
    private static readonly TimeSpan FileTimeout = TimeSpan.FromMinutes(10);

    private readonly HttpClient _http;

    /// <param name="handler">Sends the requests; it must not follow redirects. A test answers them itself.</param>
    public GitHubReleases(HttpMessageHandler handler) =>
        _http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };

    /// <exception cref="CommandException">The system has no certificate authorities.</exception>
    public static GitHubReleases Create()
    {
        var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            UseCookies = false,
            ConnectTimeout = TimeSpan.FromSeconds(15),
        };
        if (OperatingSystem.IsLinux())
        {
            handler.SslOptions = new SslClientAuthenticationOptions { CertificateChainPolicy = TrustOnlySystemRoots() };
        }

        return new GitHubReleases(handler);
    }

    public async Task<Version> FindLatestAsync(CancellationToken cancellationToken)
    {
        using var response = await WithTimeoutAsync(
            token => SendAsync(new Uri($"{Releases}/latest"), token), cancellationToken);
        const string releasePage = $"{Releases}/tag/v";
        var page = response.Headers.Location?.OriginalString ?? "";
        if (page == Releases)
        {
            // GitHub sends the visitor to the empty list of releases.
            throw new CommandException("There is no release yet, so there is nothing to update to. Nothing was changed.");
        }

        return page.StartsWith(releasePage, StringComparison.Ordinal)
            && ReleaseVersion.Parse(page[releasePage.Length..]) is { } version
            ? version
            : throw new CommandException(
                $"GitHub did not name a newest release (HTTP {(int)response.StatusCode})", ExitCodes.InternalError);
    }

    public Task<byte[]> DownloadAsync(Version version, string asset, int maxBytes, CancellationToken cancellationToken) =>
        WithTimeoutAsync(
            async token =>
            {
                var address = new Uri($"{Releases}/download/{ReleaseAssets.TagFor(version.ToString())}/{asset}");
                using var response = await FollowAsync(address, token);
                if (response.StatusCode == HttpStatusCode.NotFound)
                {
                    throw new CommandException($"There is no release {version} with the file {asset}");
                }

                if (response.StatusCode != HttpStatusCode.OK)
                {
                    throw Failed($"answered HTTP {(int)response.StatusCode} for {asset}");
                }

                return await ReadAsync(response.Content, asset, maxBytes, token);
            },
            cancellationToken);

    public void Dispose() => _http.Dispose();

    private async Task<HttpResponseMessage> FollowAsync(Uri address, CancellationToken cancellationToken)
    {
        for (var redirects = 0; redirects <= MaxRedirects; redirects++)
        {
            var response = await SendAsync(address, cancellationToken);
            if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308))
            {
                return response;
            }

            using (response)
            {
                address = response.Headers.Location is { } location ? new Uri(address, location) : address;
                if (address.Scheme != Uri.UriSchemeHttps || !address.IsDefaultPort || address.UserInfo.Length > 0
                    || !Hosts.Contains(address.IdnHost, StringComparer.Ordinal))
                {
                    throw Failed("redirected the download to a host that does not belong to it");
                }
            }
        }

        throw Failed("redirected the download too often");
    }

    private async Task<HttpResponseMessage> SendAsync(Uri address, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Headers.TryAddWithoutValidation("User-Agent", "tdkd-broker");
        return await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
    }

    private static async Task<byte[]> ReadAsync(
        HttpContent content, string asset, int maxBytes, CancellationToken cancellationToken)
    {
        await using var source = await content.ReadAsStreamAsync(cancellationToken);
        using var bytes = new MemoryStream();
        var buffer = new byte[81920];
        int count;
        while ((count = await source.ReadAsync(buffer, cancellationToken)) > 0)
        {
            if (bytes.Length + count > maxBytes)
            {
                throw Failed($"sent more than {maxBytes} bytes for {asset}");
            }

            bytes.Write(buffer, 0, count);
        }

        return bytes.ToArray();
    }

    private static async Task<T> WithTimeoutAsync<T>(
        Func<CancellationToken, Task<T>> action, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(FileTimeout);
        try
        {
            return await action(timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw Failed("did not answer in time");
        }
        catch (HttpRequestException exception)
        {
            throw Failed($"cannot be reached ({exception.HttpRequestError})");
        }
        catch (IOException)
        {
            // Includes HttpIOException, and a connection that the other side reset while the body was read.
            throw Failed("broke off the download");
        }
    }

    private static CommandException Failed(string problem) =>
        new($"GitHub {problem}. Nothing was changed.", ExitCodes.InternalError);

    private static X509ChainPolicy TrustOnlySystemRoots()
    {
        // The release signature decides whether a file is installed, so a missed revocation cannot let a wrong one in.
        var policy = new X509ChainPolicy
        {
            TrustMode = X509ChainTrustMode.CustomRootTrust,
            RevocationMode = X509RevocationMode.NoCheck,
        };
        try
        {
            policy.CustomTrustStore.AddRange(SystemTrustRoots.Load());
        }
        catch (TrustRootsException exception)
        {
            throw new CommandException(exception.Message, ExitCodes.InternalError);
        }

        return policy;
    }
}
