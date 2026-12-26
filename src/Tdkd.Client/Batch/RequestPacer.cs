using Tdkd.Client.Profiles;
using Tdkd.Client.Transport;

namespace Tdkd.Client.Batch;

/// <summary>
/// Decides when the next request of a batch may start. All questions share the limits of one account, so a rate limit that one of
/// them meets makes all of them wait.
/// </summary>
/// <param name="window">No request starts after its end, so a pause has to end before.</param>
/// <param name="jitter">
/// A little time on top of each pause, so that several programs that were limited together do not all come back at once.
/// </param>
internal sealed class RequestPacer(BatchLimits limits, SendWindow window, TimeProvider clock, Func<TimeSpan> jitter)
{
    /// <summary>After so many pauses without an answer in between, more patience does not help.</summary>
    public const int MaxPausesInRow = 6;

    private static readonly TimeSpan Minute = TimeSpan.FromSeconds(60);

    /// <summary>
    /// The shortest pauses, also when the provider asks for less: one that names a second again and again would otherwise use up all
    /// pauses while its limit still lasts. The last one counts for every further pause.
    /// </summary>
    private static readonly TimeSpan[] Backoff =
        [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(60)];

    private readonly Lock _gate = new(); // A question that lost its broker waits for its second turn next to the others.
    private readonly long _origin = clock.GetTimestamp();

    /// <summary>When the requests of the last minute started; no more of them than may start in a minute.</summary>
    private readonly Queue<TimeSpan> _starts = new();

    private TimeSpan _pauseEnd = TimeSpan.Zero;
    private int _pauses;
    private int _pausesInRow;

    /// <summary>After a pause, one request goes first. The others wait until it brings an answer.</summary>
    private bool _isProbing;

    private bool _isProbeRunning;

    private TimeSpan Now => clock.GetElapsedTime(_origin);

    /// <summary>Starts a request when one may start now.</summary>
    /// <param name="running">How many requests have no response yet.</param>
    /// <param name="ticket">Tells later which pause the request came after.</param>
    /// <param name="wait">How long to wait when none may start; null when only the end of a running request can change that.</param>
    public bool TryStart(int running, out int ticket, out TimeSpan? wait)
    {
        lock (_gate)
        {
            ticket = _pauses;
            wait = null;
            if (running >= limits.MaxParallel.Value || (_isProbing && _isProbeRunning))
            {
                return false;
            }

            if (TimeToWait() is var left && left > TimeSpan.Zero)
            {
                wait = left;
                return false;
            }

            CountStart();
            _isProbeRunning = _isProbing;
            return true;
        }
    }

    /// <summary>Waits until a request may start that belongs to a question which is running already, and starts it.</summary>
    /// <returns>False when the time of the batch is up before.</returns>
    public async Task<bool> StartAgainAsync(Func<TimeSpan, CancellationToken, Task> delay, CancellationToken cancellationToken)
    {
        while (true)
        {
            TimeSpan wait;
            lock (_gate)
            {
                wait = TimeToWait();
                if (wait <= TimeSpan.Zero && window.IsOpen)
                {
                    CountStart();
                    return true;
                }
            }

            if (!window.IsOpenAfter(wait))
            {
                return false;
            }

            await delay(wait, cancellationToken);
        }
    }

    /// <summary>Notes that a request ended without meeting a rate limit.</summary>
    /// <param name="isAnswered">Only an answer proves that the limit has passed.</param>
    public void Finish(int ticket, bool isAnswered)
    {
        lock (_gate)
        {
            // A request that was sent before the last pause says nothing about the time after it.
            if (ticket != _pauses)
            {
                return;
            }

            _isProbeRunning = false;
            if (isAnswered)
            {
                _isProbing = false;
                _pausesInRow = 0;
            }
        }
    }

    /// <summary>Makes the whole batch pause, because a request met a rate limit.</summary>
    /// <param name="asked">How long the provider asks to wait; null when it does not say.</param>
    /// <returns>False when waiting is pointless: the pause would end too late, or there were too many already.</returns>
    public bool TryPause(int ticket, TimeSpan? asked)
    {
        lock (_gate)
        {
            // It was sent before the pause that is known already, and does not make it longer.
            if (ticket != _pauses)
            {
                return true;
            }

            _isProbeRunning = false;
            if (_pausesInRow == MaxPausesInRow)
            {
                return false;
            }

            var pause = Backoff[Math.Min(_pausesInRow, Backoff.Length - 1)];
            pause = (asked > pause ? asked.Value : pause) + jitter();
            if (!window.IsOpenAfter(pause))
            {
                return false;
            }

            _pauseEnd = Now + pause;
            _pauses++;
            _pausesInRow++;
            _isProbing = true;
            return true;
        }
    }

    /// <returns>Never negative: that would look like time that is left, and nothing can wait for it.</returns>
    private TimeSpan TimeToWait()
    {
        var next = _pauseEnd;
        if (limits.RequestsPerMinute.Value > 0 && _starts.Count >= limits.RequestsPerMinute.Value
            && _starts.Peek() + Minute is var minuteEnd && minuteEnd > next)
        {
            next = minuteEnd;
        }

        var left = next - Now;
        return left > TimeSpan.Zero ? left : TimeSpan.Zero;
    }

    private void CountStart()
    {
        if (limits.RequestsPerMinute.Value == 0)
        {
            return;
        }

        if (_starts.Count >= limits.RequestsPerMinute.Value)
        {
            _starts.Dequeue();
        }

        _starts.Enqueue(Now);
    }
}
