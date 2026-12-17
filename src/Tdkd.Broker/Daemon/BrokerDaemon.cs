using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Connections.Features;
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
/// The broker while it holds keys: it serves the socket until someone locks it, its time is up, or a signal ends it, and
/// then wipes the keys before anything else.
/// </summary>
[UnsupportedOSPlatform("windows")]
internal sealed class BrokerDaemon
{
    public const string StoppedByLock = "lock";
    public const string StoppedByExpiry = "expired";
    public const string StoppedBySignal = "signal";

    private static readonly TimeSpan DrainTime = TimeSpan.FromSeconds(5);

    private readonly DaemonParts _parts;
    private readonly WebApplication _server;
    private readonly string _socketPath;
    private readonly ITimer _expiry;
    private readonly TaskCompletionSource<string> _stop = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private BrokerDaemon(DaemonParts parts, WebApplication server, string socketPath, DateTimeOffset expiresAt, TimeSpan lifetime)
    {
        _parts = parts;
        _server = server;
        _socketPath = socketPath;
        ExpiresAt = expiresAt;
        _expiry = parts.Clock.CreateTimer(_ => RequestStop(StoppedByExpiry), null, lifetime, Timeout.InfiniteTimeSpan);
    }

    public DateTimeOffset ExpiresAt { get; }

    /// <summary>Starts to serve on a socket from <see cref="BrokerSocket.Bind"/>, and takes the socket over.</summary>
    /// <param name="lifetime">After this time the daemon wipes its keys and stops.</param>
    public static async Task<BrokerDaemon> StartAsync(DaemonParts parts, Socket boundSocket, string socketPath, TimeSpan lifetime)
    {
        var expiresAt = parts.Clock.GetUtcNow() + lifetime;
        BrokerDaemon? daemon = null;
        var forwarder = new Forwarder(
            parts.Routes, parts.Keys, parts.Clients, parts.Ledger, parts.Audit, parts.Limits, parts.Clock,
            RequestHandler.ProgramVersion);
        var handler = new RequestHandler(
            parts.Routes, forwarder, parts.Ledger, expiresAt,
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
            options.ListenHandle((ulong)boundSocket.SafeHandle.DangerousGetHandle(), listen =>
            {
                listen.Protocols = HttpProtocols.Http1;
                listen.Use(AdmitOwnUserOnly);
            });
        });

        var server = builder.Build();
        server.Run(handler.HandleAsync);
        await server.StartAsync();

        // The server owns the descriptor now and closes it when it stops.
        boundSocket.SafeHandle.SetHandleAsInvalid();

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

        daemon = new BrokerDaemon(parts, server, socketPath, expiresAt, lifetime);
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

    private async Task ShutDownAsync(string reason)
    {
        // First, and before waiting for anything: from here on no request can carry a key.
        _parts.Keys.Dispose();
        await _expiry.DisposeAsync();

        // The path is given up while the server still listens: a broker that takes over waits until nothing answers at
        // the path, and from then on this one must not touch it. If a newer broker has already put its own socket there,
        // that one stays.
        if (BrokerSocket.BelongsToThisProcess(_socketPath))
        {
            File.Delete(_socketPath);
        }

        await _server.StopAsync();
        await _server.DisposeAsync();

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

    /// <summary>
    /// Drops a connection from any other user before a byte of it is read. The socket's mode already keeps others out;
    /// this holds even if the mode is changed later.
    /// </summary>
    private static Func<ConnectionDelegate, ConnectionDelegate> AdmitOwnUserOnly => next => connection =>
    {
        var socket = connection.Features.Get<IConnectionSocketFeature>()?.Socket;
        var peer = socket is null ? null : SocketPeer.Of(socket);
        if (peer is null || !IsOwnUser(peer.Value))
        {
            connection.Abort();
            return Task.CompletedTask;
        }

        connection.Items[typeof(SocketPeer)] = peer.Value;
        return next(connection);
    };

    internal static bool IsOwnUser(SocketPeer peer) => OperatingSystem.IsLinux() && peer.UserId == Hardening.LinuxProcess.EffectiveUserId;
}
