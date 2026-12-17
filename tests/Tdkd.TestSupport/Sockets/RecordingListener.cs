using System.Net.Sockets;
using System.Text;

namespace Tdkd.TestSupport.Sockets;

/// <summary>
/// A program that took over the path of a Unix socket. It keeps every byte it is sent, so a test can tell what a program
/// gives away to whoever listens there.
/// </summary>
public sealed class RecordingListener : IDisposable
{
    private readonly Socket _socket = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
    private readonly MemoryStream _received = new();
    private readonly Lock _gate = new();
    private readonly Func<string, string?> _answer;
    private int _connections;

    private RecordingListener(string socketPath, Func<string, string?> answer)
    {
        _answer = answer;
        File.Delete(socketPath);
        _socket.Bind(new UnixDomainSocketEndPoint(socketPath));
        _socket.Listen();
        _ = ServeAsync();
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
    public static RecordingListener Start(string socketPath, Func<string, string?> answer) => new(socketPath, answer);

    /// <summary>Formats a response the way a broker sends it.</summary>
    /// <param name="headers">Complete header lines, for example <c>X-Sample: 1</c>.</param>
    public static string Response(string status, string body, params string[] headers) =>
        $"HTTP/1.1 {status}\r\n{string.Concat(headers.Select(header => header + "\r\n"))}"
        + $"Content-Length: {Encoding.UTF8.GetByteCount(body)}\r\nConnection: close\r\n\r\n{body}";

    public void Dispose() => _socket.Dispose();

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
        File.WriteAllText(recordFile, $"connections={listener.Connections}\n{listener.ReceivedText}");
        return 0;
    }

    private async Task ServeAsync()
    {
        while (true)
        {
            Socket connection;
            try
            {
                connection = await _socket.AcceptAsync();
            }
            catch (Exception exception) when (exception is SocketException or ObjectDisposedException)
            {
                return;
            }

            Interlocked.Increment(ref _connections);
            _ = AnswerAsync(connection);
        }
    }

    private async Task AnswerAsync(Socket connection)
    {
        using (connection)
        {
            var head = new StringBuilder();
            var buffer = new byte[4096];
            try
            {
                int count;
                while ((count = await connection.ReceiveAsync(buffer)) > 0)
                {
                    lock (_gate)
                    {
                        _received.Write(buffer, 0, count);
                    }

                    head.Append(Encoding.Latin1.GetString(buffer, 0, count));
                    if (head.ToString().Contains("\r\n\r\n", StringComparison.Ordinal) && _answer(head.ToString()) is { } answer)
                    {
                        await connection.SendAsync(Encoding.UTF8.GetBytes(answer));
                        connection.Shutdown(SocketShutdown.Send);
                        head.Clear();
                    }
                }
            }
            catch (SocketException)
            {
                // The other side went away in the middle.
            }
        }
    }
}
