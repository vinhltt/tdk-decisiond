using System.Net.Sockets;
using System.Text;

namespace Tdkd.TestSupport.Sockets;

/// <summary>
/// A program that took over the address of a broker, a Unix socket or a pipe on Windows. It keeps every byte it is sent, so a test can tell what a program
/// gives away to whoever listens there.
/// </summary>
public sealed class RecordingListener : IDisposable
{
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(10);

    private readonly LocalListener _listener;
    private readonly MemoryStream _received = new();
    private readonly Lock _gate = new();
    private readonly Func<string, string?> _answer;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _serving;
    private int _connections;

    private RecordingListener(string address, Func<string, string?> answer)
    {
        _answer = answer;
        _listener = LocalListener.Start(address);
        _serving = ServeAsync();
    }

    public int Connections => Volatile.Read(ref _connections);

    public byte[] Received
    {
        get
        {
            lock (_gate)
            {
                return _received.ToArray();
            }
        }
    }

    public string ReceivedText => Encoding.Latin1.GetString(Received);

    /// <param name="answer">
    /// Gets the head of a request and returns the complete HTTP response. Null leaves the caller without an answer until it
    /// gives up.
    /// </param>
    public static RecordingListener Start(string address, Func<string, string?> answer) => new(address, answer);

    /// <summary>Formats a response the way a broker sends it.</summary>
    /// <param name="headers">Complete header lines, for example <c>X-Sample: 1</c>.</param>
    public static string Response(string status, string body, params string[] headers) =>
        $"HTTP/1.1 {status}\r\n{string.Concat(headers.Select(header => header + "\r\n"))}"
        + $"Content-Length: {Encoding.UTF8.GetByteCount(body)}\r\nConnection: close\r\n\r\n{body}";

    /// <summary>
    /// Takes no further connection, and returns once everything that was sent before this call is recorded. Without it, a test
    /// may look before the last bytes are read, and then finds nothing wrong. Whoever connected has to be gone by now.
    /// </summary>
    /// <exception cref="TimeoutException">Somebody is still connected.</exception>
    public async Task StopAsync()
    {
        await _stop.CancelAsync();
        await _serving.WaitAsync(StopTimeout);
    }

    public void Dispose()
    {
        _listener.Dispose();
        _stop.Dispose();
    }

    /// <summary>
    /// Runs a listener as a program of its own, for a test that needs one of another user. Prints a line once it listens, and
    /// writes what it received, or an empty file, when its standard input ends.
    /// </summary>
    internal static int RunUntilInputEnds(string socketPath, string recordFile)
    {
        using var listener = Start(socketPath, _ => null);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(socketPath, (UnixFileMode)0b110_110_110); // Anyone may connect.
        }

        Console.WriteLine("listening");
        Console.In.ReadToEnd();
        listener.StopAsync().GetAwaiter().GetResult();
        File.WriteAllText(recordFile, $"connections={listener.Connections}\n{listener.ReceivedText}");
        return 0;
    }

    private async Task ServeAsync()
    {
        var answered = new List<Task>();
        var stopped = _stop.Token;
        try
        {
            while (!stopped.IsCancellationRequested)
            {
                answered.Add(CountAndAnswerAsync(await _listener.AcceptAsync(stopped)));
            }
        }
        catch (OperationCanceledException)
        {
            // Told to stop while nobody was connecting.
        }
        catch (Exception exception) when (exception is SocketException or IOException or ObjectDisposedException)
        {
            return;
        }

        // Whoever connected just before the stop still waits to be accepted.
        while (_listener.TryAccept() is { } late)
        {
            answered.Add(CountAndAnswerAsync(late));
        }

        await Task.WhenAll(answered);
    }

    private Task CountAndAnswerAsync(Stream connection)
    {
        Interlocked.Increment(ref _connections);
        return AnswerAsync(connection);
    }

    private async Task AnswerAsync(Stream connection)
    {
        await using (connection)
        {
            var head = new StringBuilder();
            var buffer = new byte[4096];
            try
            {
                int count;
                while ((count = await connection.ReadAsync(buffer)) > 0)
                {
                    lock (_gate)
                    {
                        _received.Write(buffer, 0, count);
                    }

                    head.Append(Encoding.Latin1.GetString(buffer, 0, count));
                    if (head.ToString().Contains("\r\n\r\n", StringComparison.Ordinal) && _answer(head.ToString()) is { } answer)
                    {
                        await connection.WriteAsync(Encoding.UTF8.GetBytes(answer));
                        (connection as NetworkStream)?.Socket.Shutdown(SocketShutdown.Send);
                        head.Clear();
                    }
                }
            }
            catch (IOException)
            {
                // The other side went away in the middle.
            }
        }
    }
}
