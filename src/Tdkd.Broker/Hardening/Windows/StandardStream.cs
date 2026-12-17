using System.Runtime.Versioning;

namespace Tdkd.Broker.Hardening.Windows;

/// <summary>One of the three streams that a process gets from whoever starts it.</summary>
[SupportedOSPlatform("windows")]
internal sealed class StandardStream
{
    private readonly int _number;

    private StandardStream(int number) => _number = number;

    public static StandardStream Input { get; } = new(-10);

    public static StandardStream Output { get; } = new(-11);

    public static StandardStream Error { get; } = new(-12);

    /// <summary>Zero or minus one when the process did not get this stream.</summary>
    public nint Handle => SystemCalls.GetStdHandle(_number);

    public static bool IsUsable(nint handle) => handle is not 0 and not -1;

    /// <summary>
    /// Closes all three. A program that reads the output of this one waits until the last handle of it is gone.
    /// </summary>
    public static void CloseAll()
    {
        StandardStream[] all = [Input, Output, Error];

        // Two streams may share a handle. Closing it twice could hit something else that got the same number in between.
        nint[] handles = [.. all.Select(stream => stream.Handle).Where(IsUsable).Distinct()];
        foreach (var stream in all)
        {
            _ = SystemCalls.SetStdHandle(stream._number, 0);
        }

        foreach (var handle in handles)
        {
            _ = SystemCalls.CloseHandle(handle);
        }
    }
}
