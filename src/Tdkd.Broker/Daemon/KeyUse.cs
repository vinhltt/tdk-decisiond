namespace Tdkd.Broker.Daemon;

/// <summary>
/// Decides whether the keys of a running broker may still be used, and is the only place where their use ends. Every request
/// asks here before it can get near a key.
/// </summary>
/// <remarks>
/// No clock tells how old the keys are: the timer stands still while the computer sleeps, and the time of day jumps when
/// somebody sets it. So every look adds what has passed since the last one, by whichever of the two shows more. Neither sleep
/// nor a clock that is set back makes the keys last longer then, and not both together either. Only what happens between two
/// looks cannot be told apart, and they are seconds apart.
/// </remarks>
internal sealed class KeyUse : IAsyncDisposable
{
    private readonly KeyStore _keys;
    private readonly IBrokerListener _listener;
    private readonly DaemonPolicy _policy;
    private readonly TimeProvider _clock;
    private readonly ITimer? _expiry;
    private readonly ITimer? _check;
    private readonly CancellationTokenSource _ended = new();
    private readonly TaskCompletionSource<string> _stopReason = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _unused = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Lock _gate = new();
    private TimeSpan _age;
    private long _lastTimestamp;
    private DateTimeOffset _lastTime;
    private int _running;
    private bool _isOver;

    public KeyUse(KeyStore keys, IBrokerListener listener, DaemonPolicy policy, TimeProvider clock)
    {
        _keys = keys;
        _listener = listener;
        _policy = policy;
        _clock = clock;
        _lastTimestamp = clock.GetTimestamp();
        _lastTime = clock.GetUtcNow();
        ExpiresAt = _lastTime + policy.Lifetime;
        _expiry = policy.Lifetime is { } lifetime
            ? clock.CreateTimer(_ => Stop(BrokerDaemon.StoppedByExpiry), null, lifetime, Timeout.InfiniteTimeSpan)
            : null;
        _check = policy.ReachabilityCheck is { } interval
            ? clock.CreateTimer(_ => IsAllowed(), null, interval, interval)
            : null;
    }

    /// <summary>When the keys are wiped at the latest; null when there is no limit.</summary>
    public DateTimeOffset? ExpiresAt { get; }

    /// <summary>
    /// Canceled when the keys are wiped, whatever the reason. Everything that waits for an upstream or works on its answer has
    /// to end with it, also when the client has gone and nobody waits for the result any more.
    /// </summary>
    public CancellationToken Ended => _ended.Token;

    /// <summary>Completes with the first reason why the broker has to stop.</summary>
    public Task<string> StopReason => _stopReason.Task;

    /// <summary>
    /// Completes once the keys are wiped and every <see cref="TryBegin"/> has its <see cref="End"/>. From then on nothing uses
    /// a key or a copy of one.
    /// </summary>
    public Task Unused => _unused.Task;

    /// <summary>
    /// False when the keys may not be used any more. When it is this call that finds out, it wipes them and stops the broker.
    /// </summary>
    /// <remarks>Called from a timer as well, so it must not throw.</remarks>
    public bool IsAllowed()
    {
        if (IsTimeUp())
        {
            Stop(BrokerDaemon.StoppedByExpiry);
        }
        else if (_policy.ReachabilityCheck is not null && !_listener.IsReachable)
        {
            Stop(BrokerDaemon.StoppedByLostAddress);
        }

        return !_ended.IsCancellationRequested;
    }

    /// <summary>
    /// Announces work that uses a key. The broker gives its address up only after that work has ended, so whoever waits for a
    /// free address also waits for the work.
    /// </summary>
    /// <returns>False when the keys may not be used any more; the work must not start then.</returns>
    public bool TryBegin()
    {
        if (!IsAllowed())
        {
            return false;
        }

        lock (_gate)
        {
            if (_isOver)
            {
                return false;
            }

            _running++;
            return true;
        }
    }

    /// <summary>The work that <see cref="TryBegin"/> announced has ended, its copies of the key included.</summary>
    public void End()
    {
        lock (_gate)
        {
            _running--;
            CompleteWhenUnused();
        }
    }

    /// <summary>Wipes the keys and cancels what still runs. The broker goes on until <see cref="Stop"/>.</summary>
    public void Wipe()
    {
        _keys.Dispose();
        lock (_gate)
        {
            _isOver = true;
            CompleteWhenUnused();
        }

        // The token counts as canceled when this returns. What hangs on it runs elsewhere, so it cannot hold up the caller.
        _ = _ended.CancelAsync();
    }

    /// <summary>Wipes the keys and asks the broker to stop. The first reason given is the one that is recorded.</summary>
    public void Stop(string reason)
    {
        Wipe();
        _stopReason.TrySetResult(reason);
    }

    /// <summary>Ends the checks. The token stays usable, because work that is being canceled may still look at it.</summary>
    public async ValueTask DisposeAsync()
    {
        if (_expiry is not null)
        {
            await _expiry.DisposeAsync();
        }

        if (_check is not null)
        {
            await _check.DisposeAsync();
        }
    }

    private bool IsTimeUp()
    {
        lock (_gate)
        {
            var (timestamp, time) = (_clock.GetTimestamp(), _clock.GetUtcNow());
            var awake = _clock.GetElapsedTime(_lastTimestamp, timestamp);
            var shown = time - _lastTime;
            (_lastTimestamp, _lastTime) = (timestamp, time);
            _age += awake > shown ? awake : shown;
            return _age >= _policy.Lifetime;
        }
    }

    private void CompleteWhenUnused()
    {
        if (_isOver && _running == 0)
        {
            _unused.TrySetResult();
        }
    }
}
