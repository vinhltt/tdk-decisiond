using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Tdkd.Contracts.Configuration;

namespace Tdkd.Client.Update;

/// <summary>
/// Asks GitHub for the newest release at most once a day and remembers the answer in the state folder. The request carries
/// nothing about the user or this installation.
/// </summary>
internal sealed class ReleaseUpdateCheck : IUpdateCheck
{
    public const string CacheFileName = "newest-release";

    private const string Releases = "https://github.com/vinhltt/tdk-decisions/releases";
    private const int MaxCacheBytes = 64;

    private static readonly TimeSpan CheckInterval = TimeSpan.FromDays(1);

    private readonly string _cacheFile;
    private readonly Func<HttpMessageHandler> _createHandler;
    private readonly TimeProvider _clock;
    private readonly TimeSpan _timeout;

    public ReleaseUpdateCheck()
        : this(
            TdkdPaths.For(UserEnvironment.Current).StateDirectory, CreateHandler, TimeProvider.System, TimeSpan.FromSeconds(2))
    {
    }

    /// <param name="createHandler">Called only when GitHub is asked. The handler must not follow redirects.</param>
    /// <param name="timeout">The longest time <c>tdkd status</c> may wait for the answer.</param>
    internal ReleaseUpdateCheck(
        string stateDirectory, Func<HttpMessageHandler> createHandler, TimeProvider clock, TimeSpan timeout)
    {
        _cacheFile = Path.Combine(stateDirectory, CacheFileName);
        _createHandler = createHandler;
        _clock = clock;
        _timeout = timeout;
    }

    public async Task<string?> FindNewerVersionAsync(string currentVersion, CancellationToken cancellationToken)
    {
        // A development build is no release, so there is nothing to update it from.
        if (ParseVersion(currentVersion) is not { } current)
        {
            return null;
        }

        try
        {
            return await FindNewestAsync(cancellationToken) is { } newest && newest > current ? newest.ToString() : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Another status reads the cache right now, or the state folder cannot be written.
            return null;
        }
    }

    private async Task<Version?> FindNewestAsync(CancellationToken cancellationToken)
    {
        Version? known;
        using (var cache = OpenCache())
        {
            known = ParseTag(Read(cache));
            var age = _clock.GetUtcNow() - File.GetLastWriteTimeUtc(cache.SafeFileHandle);
            if (cache.Length > 0 && age >= TimeSpan.Zero && age < CheckInterval)
            {
                return known;
            }

            // Written before the question is asked: an attempt counts too, so a machine without a network waits once a day
            // and not every time, and a folder that cannot be written never leads to a question.
            Write(cache, known);
        }

        if (await TryAskAsync(cancellationToken) is not { } newest)
        {
            return known;
        }

        using (var cache = OpenCache())
        {
            Write(cache, newest);
        }

        return newest;
    }

    /// <summary>Returns null when GitHub cannot be reached, does not answer in time, or names no release.</summary>
    private async Task<Version?> TryAskAsync(CancellationToken cancellationToken)
    {
        try
        {
            // Some steps, such as a name lookup, do not stop when they are told to, so the wait itself has a limit.
            return await Task.Run(() => AskAsync(cancellationToken), cancellationToken).WaitAsync(_timeout, cancellationToken);
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or TimeoutException
            or CryptographicException or OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
    }

    private async Task<Version?> AskAsync(CancellationToken cancellationToken)
    {
        using var http = new HttpClient(_createHandler()) { Timeout = _timeout };
        using var request = new HttpRequestMessage(HttpMethod.Head, $"{Releases}/latest");
        request.Headers.TryAddWithoutValidation("User-Agent", "tdkd");
        using var response = await http.SendAsync(request, cancellationToken);

        // GitHub answers with a redirect to the page of the newest release, which is named after its tag.
        const string releasePage = $"{Releases}/tag/";
        var page = response.Headers.Location?.OriginalString ?? "";
        return page.StartsWith(releasePage, StringComparison.Ordinal) ? ParseTag(page[releasePage.Length..]) : null;
    }

    private FileStream OpenCache()
    {
        var folder = Path.GetDirectoryName(_cacheFile)!;
        var options = new FileStreamOptions
        {
            Mode = FileMode.OpenOrCreate,
            Access = FileAccess.ReadWrite,
            Share = FileShare.None,
        };
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(folder);
        }
        else
        {
            Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        return new FileStream(_cacheFile, options);
    }

    private static string Read(FileStream cache)
    {
        var content = new byte[MaxCacheBytes];
        return Encoding.ASCII.GetString(content, 0, cache.ReadAtLeast(content, content.Length, throwOnEndOfStream: false));
    }

    /// <summary>Replaces the content, which also sets the time of the last attempt.</summary>
    private void Write(FileStream cache, Version? newest)
    {
        cache.SetLength(0);
        cache.Write(Encoding.ASCII.GetBytes(newest is null ? "unknown" : $"v{newest}"));
        cache.Flush();
        File.SetLastWriteTimeUtc(cache.SafeFileHandle, _clock.GetUtcNow().UtcDateTime);
    }

    /// <summary>Returns null for everything but <c>v1.2.3</c>, so no other text from the file or the network is ever shown.</summary>
    private static Version? ParseTag(string text) => text.StartsWith('v') ? ParseVersion(text[1..]) : null;

    private static Version? ParseVersion(string text) =>
        Version.TryParse(text, out var version) && version is { Build: >= 0, Revision: -1 } && version.ToString() == text
            ? version
            : null;

    private static HttpMessageHandler CreateHandler()
    {
        var handler = new SocketsHttpHandler { UseProxy = false, UseCookies = false, AllowAutoRedirect = false };
        if (OperatingSystem.IsLinux())
        {
            var policy = new X509ChainPolicy
            {
                TrustMode = X509ChainTrustMode.CustomRootTrust,
                RevocationMode = X509RevocationMode.NoCheck,
            };
            policy.CustomTrustStore.AddRange(SystemAuthorities.Load());
            handler.SslOptions = new SslClientAuthenticationOptions { CertificateChainPolicy = policy };
        }

        return handler;
    }
}
