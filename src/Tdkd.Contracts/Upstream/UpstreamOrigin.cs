using System.Diagnostics.CodeAnalysis;

namespace Tdkd.Contracts.Upstream;

/// <summary>
/// Scheme, host and port of an upstream, and nothing else. Plain <c>http</c> is accepted only for a loopback host, because a
/// key sent over it would otherwise cross the network in clear text.
/// </summary>
public sealed record UpstreamOrigin
{
    private static readonly string[] LoopbackHosts = ["127.0.0.1", "[::1]", "localhost"];

    private UpstreamOrigin(Uri uri)
    {
        Uri = uri;
        IsLoopback = LoopbackHosts.Contains(uri.Host, StringComparer.OrdinalIgnoreCase);
    }

    public Uri Uri { get; }

    public bool IsLoopback { get; }

    /// <summary>
    /// Why no key may go to this origin, worded for the person who declared it, or null when one may. With https, the
    /// certificate proves who answers. Over plain http nothing does, so the address must at least be fixed: a name is looked up
    /// each time, and what it leads to can be another program than the one that was meant, or another machine.
    /// </summary>
    public string? KeyProblem => Uri.Scheme == Uri.UriSchemeHttp && Uri.HostNameType == UriHostNameType.Dns
        ? $"A key goes over plain http only to an address written as a number. Use {WithHost("127.0.0.1")} or {WithHost("[::1]")}"
        : null;

    /// <summary>Parses a built-in origin, which is known to be valid.</summary>
    public static UpstreamOrigin Parse(string text) =>
        TryParse(text, out var origin, out var problem) ? origin : throw new FormatException(problem);

    /// <param name="problem">Why the text was refused, worded for the person who typed it.</param>
    public static bool TryParse(
        string text,
        [NotNullWhen(true)] out UpstreamOrigin? origin,
        [NotNullWhen(false)] out string? problem)
    {
        origin = null;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Host.Length == 0)
        {
            problem = "The origin must look like https://host or https://host:port";
            return false;
        }

        if (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
        {
            problem = "The origin must use https";
            return false;
        }

        if (uri.UserInfo.Length > 0 || uri.AbsolutePath != "/" || uri.Query.Length > 0 || uri.Fragment.Length > 0)
        {
            problem = "The origin must not contain a user name, path, query or fragment";
            return false;
        }

        var candidate = new UpstreamOrigin(uri);
        if (uri.Scheme == Uri.UriSchemeHttp && !candidate.IsLoopback)
        {
            problem = "Plain http is allowed only for 127.0.0.1, ::1 or localhost";
            return false;
        }

        origin = candidate;
        problem = null;
        return true;
    }

    private string WithHost(string host) => new UriBuilder(Uri) { Host = host }.Uri.GetLeftPart(UriPartial.Authority);

    /// <summary>The origin without a trailing slash, for example <c>https://host:8443</c>.</summary>
    public override string ToString() => Uri.GetLeftPart(UriPartial.Authority);
}
