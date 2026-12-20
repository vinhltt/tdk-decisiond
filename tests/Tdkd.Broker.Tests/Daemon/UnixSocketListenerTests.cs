using System.Net.Sockets;
using System.Runtime.Versioning;
using Tdkd.Broker.Daemon;
using Tdkd.TestSupport;

namespace Tdkd.Broker.Tests.Daemon;

/// <summary>The listener knows its own socket from everything else that can be at the same path.</summary>
[UnsupportedOSPlatform("windows")]
public sealed class UnixSocketListenerTests : IDisposable
{
    private readonly TemporaryDirectory _directory = new();

    public UnixSocketListenerTests() => Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows has a pipe instead");

    private string Folder => _directory.PathOf("run");

    private string SocketPath => Path.Combine(Folder, "b.sock");

    public void Dispose() => _directory.Dispose();

    [Fact]
    public void A_listener_is_reachable_until_it_gives_its_address_up()
    {
        using var listener = Listen();
        Assert.True(listener.IsReachable);

        listener.Release();

        Assert.False(listener.IsReachable);
        Assert.False(File.Exists(SocketPath), "The socket is still there");
    }

    [Fact]
    public void A_listener_without_its_folder_is_not_reachable_and_can_still_give_its_address_up()
    {
        using var listener = Listen();

        Directory.Delete(Folder, recursive: true);

        Assert.False(listener.IsReachable);
        listener.Release();
    }

    [Fact]
    public void Another_file_at_the_path_is_neither_taken_for_the_socket_nor_deleted()
    {
        using var listener = Listen();

        File.Delete(SocketPath);
        File.WriteAllText(SocketPath, "sample");

        Assert.False(listener.IsReachable);
        listener.Release();
        Assert.Equal("sample", File.ReadAllText(SocketPath));
    }

    /// <summary>
    /// Some file systems give the number of a deleted file to the next new one at once. An open socket keeps its number, so
    /// this holds there too. It is tried often, because a file system is free to choose.
    /// </summary>
    [Fact]
    public void The_socket_of_another_broker_is_neither_taken_for_the_own_one_nor_deleted()
    {
        using var listener = Listen();
        for (var attempt = 0; attempt < 50; attempt++)
        {
            // Binding removes the socket that was there.
            using var other = Listen();

            Assert.False(listener.IsReachable);
            listener.Release();
            Assert.True(other.IsReachable);
        }
    }

    private UnixSocketListener Listen() => new(BrokerSocket.Bind(SocketPath), SocketPath, _ => true);
}
