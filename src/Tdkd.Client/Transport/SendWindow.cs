namespace Tdkd.Client.Transport;

/// <summary>
/// The time in which one command may send requests. An agent waits for the command and gives up on it after a while, so a
/// request that is sent too late costs money for an answer that nobody reads.
/// </summary>
/// <remarks>It starts when it is created.</remarks>
internal sealed class SendWindow(TimeProvider clock, TimeSpan length)
{
    /// <summary>The latest attempt for a single model: four that take a minute each, with pauses of half a minute.</summary>
    public static readonly TimeSpan Length = TimeSpan.FromSeconds(270);

    /// <summary>For a batch. It leaves the last request the minute that the broker waits for an answer.</summary>
    public static readonly TimeSpan BatchLength = TimeSpan.FromSeconds(480);

    private readonly long _start = clock.GetTimestamp();

    /// <summary>The time for one question.</summary>
    public SendWindow(TimeProvider clock)
        : this(clock, Length)
    {
    }

    public bool IsOpen => IsOpenAfter(TimeSpan.Zero);

    /// <summary>Whether a request may still be sent when <paramref name="pause"/> is over.</summary>
    public bool IsOpenAfter(TimeSpan pause) => clock.GetElapsedTime(_start) + pause <= length;
}
