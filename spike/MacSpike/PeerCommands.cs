using System.Net.Sockets;
using Tdkd.Broker.Daemon;

namespace MacSpike;

/// <summary>Two processes that ask the kernel about each other.</summary>
internal static class PeerCommands
{
    public static async Task<int> ServeAsync(IReadOnlyDictionary<string, string> options)
    {
        using var listener = BrokerSocket.Bind(options["--socket"]);
        listener.Listen(8);
        if (options.ContainsKey("--open-to-everyone"))
        {
            // For the test with another user; the product never does this.
            File.SetUnixFileMode(Path.GetDirectoryName(options["--socket"])!, (UnixFileMode)0b111_101_101);
            File.SetUnixFileMode(options["--socket"], (UnixFileMode)0b110_110_110);
        }

        Console.WriteLine($"server pid={Environment.ProcessId} own_socket={BrokerSocket.BelongsToThisProcess(options["--socket"])}");
        File.WriteAllText(options["--ready-file"], "ready");
        (await listener.AcceptAsync()).Dispose(); // the connection of BelongsToThisProcess
        for (var index = 0; index < int.Parse(options["--count"], System.Globalization.CultureInfo.InvariantCulture); index++)
        {
            using var connection = await listener.AcceptAsync();
            if (options.TryGetValue("--wait-ms", out var wait))
            {
                await Task.Delay(int.Parse(wait, System.Globalization.CultureInfo.InvariantCulture));
            }

            Console.WriteLine($"server sees {Describe(connection)}");
        }

        return 0;
    }

    public static async Task<int> ConnectAsync(IReadOnlyDictionary<string, string> options)
    {
        using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        await socket.ConnectAsync(new UnixDomainSocketEndPoint(options["--socket"]));
        Console.WriteLine($"client pid={Environment.ProcessId} sees {Describe(socket)}");
        if (!options.ContainsKey("--leave"))
        {
            // Until the server has asked about this process and closed the connection.
            _ = await socket.ReceiveAsync(new byte[1]);
        }

        return 0;
    }

    /// <summary>Binds at a path of a given length, the way the product does.</summary>
    public static int Bind(IReadOnlyDictionary<string, string> options)
    {
        try
        {
            using var socket = BrokerSocket.Bind(options["--socket"]);
            Console.WriteLine($"bound length={System.Text.Encoding.UTF8.GetByteCount(options["--socket"])} mode={File.GetUnixFileMode(options["--socket"])}");
            return 0;
        }
        catch (BrokerChannelException exception)
        {
            Console.WriteLine($"refused length={System.Text.Encoding.UTF8.GetByteCount(options["--socket"])} {exception.InnerException?.Message ?? "too long"}");
            return 1;
        }
    }

    private static string Describe(Socket socket)
    {
        var peer = SocketPeer.Of(socket);
        var (result, user, group) = SocketPeer.PeerByFunction(socket);
        return peer is null
            ? $"nothing, getpeereid={result}"
            : $"pid={peer.Value.ProcessId} uid={peer.Value.UserId} cwd={peer.Value.WorkingDirectory() ?? "unreadable"} "
                + $"getpeereid={result}:{user}:{group}";
    }
}
