namespace Tdkd.Contracts.Protocol;

/// <summary>
/// The HTTP/1.1 protocol between <c>tdkd</c> and <c>tdkd-broker</c> over a Unix socket or a named pipe.
/// </summary>
/// <remarks>
/// <para>The socket has no unlock call and no route that returns a key.</para>
/// <para>
/// <c>POST /forward</c>: the body is the upstream request body, passed on unchanged as <c>application/json</c>. The broker
/// drops every authentication header the client sends and adds the real one. The response carries the upstream status and
/// body. A response produced by the broker itself carries <see cref="ErrorHeader"/> and a <see cref="BrokerError"/> body;
/// the broker removes any <c>X-Tdkd-*</c> header an upstream sends, so the header tells the two apart.
/// </para>
/// <para><c>GET /status</c> returns a <see cref="BrokerStatus"/>.</para>
/// <para>
/// <c>POST /lock</c> wipes the keys, answers 204 and ends the broker. A broker that runs as a service refuses it, because
/// any program of an allowed user could send it. A request with <see cref="FinalStatusHeader"/> gets 200 and a last
/// <see cref="BrokerStatus"/> instead, with everything that was counted. A broker that does not know the header answers 204.
/// </para>
/// </remarks>
public static class BrokerProtocol
{
    /// <summary>Sent by both sides in <see cref="VersionHeader"/>. Any other value is a mismatch.</summary>
    public const string Version = "1";

    public const string ForwardPath = "/forward";
    public const string StatusPath = "/status";
    public const string LockPath = "/lock";

    /// <summary>Protocol version. Required on every request and present on every broker response.</summary>
    public const string VersionHeader = "X-Tdkd-Protocol";

    /// <summary>Profile whose key and budget the request uses.</summary>
    public const string ProfileHeader = "X-Tdkd-Profile";

    /// <summary>Binding inside the profile: a built-in provider name or a declared endpoint name.</summary>
    public const string BindingHeader = "X-Tdkd-Binding";

    public const string UpstreamMethodHeader = "X-Tdkd-Upstream-Method";

    /// <summary>
    /// Path exactly as the route table lists it. A route with an account id lists it as a placeholder, and the client sends
    /// that placeholder literally; only the broker knows the value.
    /// </summary>
    public const string UpstreamPathHeader = "X-Tdkd-Upstream-Path";

    /// <summary>
    /// Sent with <see cref="LockPath"/>, with any value, by a broker that takes over and goes on counting where this one stops.
    /// </summary>
    public const string FinalStatusHeader = "X-Tdkd-Final-Status";

    /// <summary>Carries the <see cref="BrokerError.Code"/> when the broker, not the upstream, produced the response.</summary>
    public const string ErrorHeader = "X-Tdkd-Error";
}
