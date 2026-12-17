using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Tdkd.TestSupport.Upstream;

/// <summary>
/// An HTTP proxy that reads everything sent through it. It answers every tunnel itself with a certificate of its own, the
/// way a man in the middle does, so it sees the headers of any client that trusts that certificate.
/// </summary>
public sealed class RecordingProxy : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly X509Certificate2 _certificate;
    private readonly ConcurrentQueue<string> _received = new();
    private readonly Task _serving;
    private int _connections;

    /// <param name="certificate">Shown to clients that open a tunnel, whatever host they ask for.</param>
    public RecordingProxy(X509Certificate2 certificate)
    {
        _certificate = certificate;
        _listener.Start();
        _serving = ServeAsync();
    }

    public string Address => $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}";

    public int Connections => Volatile.Read(ref _connections);

    /// <summary>The request heads of all clients, those inside a tunnel included.</summary>
    public string Received => string.Join('\n', _received);

    public async ValueTask DisposeAsync()
    {
        _listener.Stop();
        await _serving;
        _certificate.Dispose();
    }

    private async Task ServeAsync()
    {
        while (true)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync();
            }
            catch (Exception exception) when (exception is SocketException or ObjectDisposedException)
            {
                return;
            }

            Interlocked.Increment(ref _connections);
            _ = AnswerAsync(client);
        }
    }

    private async Task AnswerAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                await using var stream = client.GetStream();
                var head = await ReadHeadAsync(stream);
                if (!head.StartsWith("CONNECT ", StringComparison.Ordinal))
                {
                    await WriteAsync(stream, "HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\n{}");
                    return;
                }

                await WriteAsync(stream, "HTTP/1.1 200 Connection established\r\n\r\n");
                await using var tunnel = new SslStream(stream);
                await tunnel.AuthenticateAsServerAsync(_certificate);
                await ReadHeadAsync(tunnel);
                await WriteAsync(tunnel, "HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\n{}");
            }
            catch (Exception exception) when (exception is IOException or System.Security.Authentication.AuthenticationException)
            {
                // The client gave up, for example because it does not trust the certificate.
            }
        }
    }

    private async Task<string> ReadHeadAsync(Stream stream)
    {
        var head = new StringBuilder();
        var buffer = new byte[4096];
        int count;
        while (!head.ToString().Contains("\r\n\r\n", StringComparison.Ordinal) && (count = await stream.ReadAsync(buffer)) > 0)
        {
            head.Append(Encoding.Latin1.GetString(buffer, 0, count));
        }

        _received.Enqueue(head.ToString());
        return head.ToString();
    }

    private static Task WriteAsync(Stream stream, string text) => stream.WriteAsync(Encoding.ASCII.GetBytes(text)).AsTask();
}
