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

    /// <summary>How long requests that are running get to end after the keys are wiped.</summary>
    public static readonly TimeSpan DrainTime = TimeSpan.FromSeconds(5);

    private readonly DaemonParts _parts;
    private readonly WebApplication _server;
    private readonly IBrokerListener _listener;
    private readonly ITimer? _expiry;
    private readonly ITimer? _reachabilityCheck;
    private readonly TaskCompletionSource<string> _stop = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private BrokerDaemon(
        DaemonParts parts, WebApplication server, IBrokerListener listener, DaemonPolicy policy, DateTimeOffset? expiresAt)
    {
        _parts = parts;
        _server = server;
        _listener = listener;
        ExpiresAt = expiresAt;
        _expiry = policy.Lifetime is { } lifetime
            ? parts.Clock.CreateTimer(_ => RequestStop(StoppedByExpiry), null, lifetime, Timeout.InfiniteTimeSpan)
            : null;
        _reachabilityCheck = policy.ReachabilityCheck is { } interval
            ? parts.Clock.CreateTimer(_ => StopIfUnreachable(), null, interval, interval)
            : null;
    }

    /// <summary>When the keys are wiped; null when there is no limit.</summary>
    public DateTimeOffset? ExpiresAt { get; }

    /// <summary>Starts to serve. On success the daemon owns the listener; when this throws, the caller still does.</summary>
    public static async Task<BrokerDaemon> StartAsync(DaemonParts parts, IBrokerListener listener, DaemonPolicy policy)
    {
        var expiresAt = parts.Clock.GetUtcNow() + policy.Lifetime;
        BrokerDaemon? daemon = null;
        var forwarder = new Forwarder(
            parts.Routes, parts.Keys, parts.Clients, parts.Ledger, parts.Audit, parts.Limits, parts.Clock,
            RequestHandler.ProgramVersion, policy);
        var handler = new RequestHandler(
            parts.Routes, forwarder, parts.Ledger, policy, expiresAt,
            wipeKeys: parts.Keys.Dispose,
            stopAfterLock: () => daemon!.RequestStop(StoppedByLock));

        // An empty builder reads no settings file and no environment variable, so nothing outside can reconfigure the server.
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        builder.Services.Configure<HostOptions>(options => options.ShutdownTimeout = DrainTime);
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
                return next(connection);
            });
        });

        var server = builder.Build();
        server.Run(handler.HandleAsync);
        await server.StartAsync();
        listener.HandOver();

        try
        {
            parts.Audit.Write(new AuditEntry { Time = parts.Clock.GetUtcNow(), Event = AuditEntry.Started });
        }
        catch (IOException)
        {
            // Nobody would stop a server whose start is reported as failed.
            await server.DisposeAsync();
            throw;
        }

        daemon = new BrokerDaemon(parts, server, listener, policy, expiresAt);
        return daemon;
    }

    /// <summary>Asks the daemon to wipe its keys and stop. The first reason given is the one that is recorded.</summary>
    public void RequestStop(string reason) => _stop.TrySetResult(reason);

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
            var reason = await _stop.Task;
            await ShutDownAsync(reason);
            return reason;
        }
        finally
        {
            signals.ForEach(registration => registration.Dispose());
        }
    }

    /// <summary>
    /// A broker that was told to lock also gives its address up, but only after that request, whose reason then stays.
    /// </summary>
    private void StopIfUnreachable()
    {
        if (!_listener.IsReachable)
        {
            RequestStop(StoppedByLostAddress);
        }
    }

    private async Task ShutDownAsync(string reason)
    {
        // First, and before waiting for anything: from here on no request can carry a key.
        _parts.Keys.Dispose();
        if (_expiry is not null)
        {
            await _expiry.DisposeAsync();
        }

        if (_reachabilityCheck is not null)
        {
            await _reachabilityCheck.DisposeAsync();
        }

        // Before the server stops: a broker that takes over waits until nothing answers at the address.
        _listener.Release();
        await _server.StopAsync();
        await _server.DisposeAsync();
        _listener.Dispose();

        _parts.Clients.Dispose();
        try
        {
            _parts.Audit.Write(new AuditEntry { Time = _parts.Clock.GetUtcNow(), Event = AuditEntry.Stopped, Error = reason });
        }
        catch (IOException)
        {
            // The keys are wiped and the socket is gone; a full disk must not keep the process alive.
        }
    }
}
