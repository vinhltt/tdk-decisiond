using System.Runtime.InteropServices;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Tdkd.Broker.Daemon;

/// <summary>What a running broker consists of. The daemon takes ownership of the disposable parts.</summary>
internal sealed record DaemonParts(
    RouteTable Routes,
    KeyStore Keys,
    UpstreamClients Clients,
    IBudgetLedger Ledger,
    IAuditLog Audit,
    ForwardLimits Limits,
    TimeProvider Clock);

/// <summary>
/// The broker while it holds keys: it serves the socket until someone locks it, its time is up, nobody can reach it any more,
/// or a signal ends it, and then wipes the keys before anything else.
/// </summary>
internal sealed class BrokerDaemon
{
    public const string StoppedByLock = "lock";
    public const string StoppedByExpiry = "expired";
    public const string StoppedBySignal = "signal";
    public const string StoppedByLostAddress = "unreachable";

    /// <summary>
    /// How long the broker takes to stop at most. Requests that are running are canceled when the keys are wiped, so it waits
    /// this long only for one that does not end.
    /// </summary>
    public static readonly TimeSpan DrainTime = TimeSpan.FromSeconds(5);

    /// <summary>
    /// How long a client gets to read an answer that is ready. It is on the same computer, so one that needs longer does not read
    /// at all, for example because the user has suspended it.
    /// </summary>
    public static readonly TimeSpan AnswerTime = TimeSpan.FromSeconds(1);

    private readonly DaemonParts _parts;
    private readonly WebApplication _server;
    private readonly IBrokerListener _listener;
    private readonly KeyUse _keyUse;

    private BrokerDaemon(DaemonParts parts, WebApplication server, IBrokerListener listener, KeyUse keyUse)
    {
        _parts = parts;
        _server = server;
        _listener = listener;
        _keyUse = keyUse;
    }

    /// <summary>When the keys are wiped at the latest; null when there is no limit.</summary>
    public DateTimeOffset? ExpiresAt => _keyUse.ExpiresAt;

    /// <summary>Starts to serve. On success the daemon owns the listener; when this throws, the caller still does.</summary>
    public static async Task<BrokerDaemon> StartAsync(DaemonParts parts, IBrokerListener listener, DaemonPolicy policy)
    {
        var keyUse = new KeyUse(parts.Keys, listener, policy, parts.Clock);
        try
        {
            return new BrokerDaemon(parts, await ServeAsync(parts, listener, policy, keyUse), listener, keyUse);
        }
        catch
        {
            await keyUse.DisposeAsync();
            throw;
        }
    }

    private static async Task<WebApplication> ServeAsync(
        DaemonParts parts, IBrokerListener listener, DaemonPolicy policy, KeyUse keyUse)
    {
        var forwarder = new Forwarder(
            parts.Routes, parts.Keys, parts.Clients, parts.Ledger, parts.Audit, parts.Limits, parts.Clock,
            RequestHandler.ProgramVersion, policy);
        var handler = new RequestHandler(parts.Routes, forwarder, parts.Ledger, policy, keyUse);

        // An empty builder reads no settings file and no environment variable, so nothing outside can reconfigure the server.
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        builder.WebHost.UseKestrelCore().ConfigureKestrel(options =>
        {
            options.AddServerHeader = false;

            // The forwarder enforces its own limit, so that the client gets the broker's error and not a bare status.
            options.Limits.MaxRequestBodySize = null;
        });
        listener.AddTo(builder.WebHost, listen =>
        {
            listen.Protocols = HttpProtocols.Http1;
            listen.Use(next => connection =>
            {
                if (listener.Admit(connection) is not { } peer)
                {
                    connection.Abort();
                    return Task.CompletedTask;
                }

                connection.Items[typeof(BrokerPeer)] = peer;
                connection.Items[RequestHandler.ConnectionClosedItem] = connection.ConnectionClosed;
                return next(connection);
            });
        });

        var server = builder.Build();
        server.Run(handler.HandleAsync);
        try
        {
            await server.StartAsync();
            parts.Audit.Write(new AuditEntry { Time = parts.Clock.GetUtcNow(), Event = AuditEntry.Started });
        }
        catch
        {
            // Nobody would stop a server whose start is reported as failed.
            await server.DisposeAsync();
            throw;
        }

        return server;
    }

    /// <summary>Wipes the keys and asks the daemon to stop. The first reason given is the one that is recorded.</summary>
    public void RequestStop(string reason) => _keyUse.Stop(reason);

    /// <summary>Serves until a stop is requested, then shuts down. Returns the reason.</summary>
    /// <param name="handleSignals">Stop on the signals that would otherwise end the process without wiping anything.</param>
    public async Task<string> RunAsync(bool handleSignals)
    {
        var signals = new List<PosixSignalRegistration>();
        if (handleSignals)
        {
            foreach (var signal in (PosixSignal[])[PosixSignal.SIGTERM, PosixSignal.SIGINT, PosixSignal.SIGHUP, PosixSignal.SIGQUIT])
            {
                signals.Add(PosixSignalRegistration.Create(signal, context =>
                {
                    context.Cancel = true;
                    RequestStop(StoppedBySignal);
                }));
            }
        }

        try
        {
            var reason = await _keyUse.StopReason;
            await ShutDownAsync(reason);
            return reason;
        }
        finally
        {
            signals.ForEach(registration => registration.Dispose());
        }
    }

    private async Task ShutDownAsync(string reason)
    {
        // The keys are wiped already, and what still ran with one was canceled. Everything here happens before the address is
        // free, because whoever asked this broker to stop takes that as the sign that it has.
        await _keyUse.DisposeAsync();
        using var limit = new CancellationTokenSource(DrainTime);
        try
        {
            await _keyUse.Unused.WaitAsync(limit.Token);
        }
        catch (OperationCanceledException)
        {
            // Closing its connection ends the request below, and the end of the process does in any case.
        }

        // The connections to the providers hold copies of what was sent on them.
        _parts.Clients.Dispose();

        using (var answering = CancellationTokenSource.CreateLinkedTokenSource(limit.Token))
        {
            answering.CancelAfter(AnswerTime);
            await _server.StopAsync(answering.Token);
            await _server.DisposeAsync();
        }

        try
        {
            _parts.Audit.Write(new AuditEntry { Time = _parts.Clock.GetUtcNow(), Event = AuditEntry.Stopped, Error = reason });
        }
        catch (IOException)
        {
            // The keys are wiped; a full disk must not keep the address or the process alive.
        }

        _listener.Release();
        _listener.Dispose();
    }
}
