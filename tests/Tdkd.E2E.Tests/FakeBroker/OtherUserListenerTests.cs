using Tdkd.Contracts;
using Tdkd.E2E.Tests.Support;
using Tdkd.TestSupport;

namespace Tdkd.E2E.Tests.FakeBroker;

[Trait("Category", "NeedsAdministrator")]
public class OtherUserListenerTests
{
    public OtherUserListenerTests() => Requirements.Linux(
        "The other user gets a folder for a socket here. On Windows, the owner of a pipe has its own tests");

    [Fact]
    public async Task The_client_sends_nothing_to_a_listener_of_another_user()
    {
        await using var user = new BrokerSandbox();
        using var shared = new SharedDirectory();
        var prefix = await OtherUser.RequireAsync();
        using var listener = await ListenerProcess.StartAsync(prefix, shared.SocketPath, shared.RecordFile);

        var status = await user.RunClientInAsync(null, ["status"], shared.Environment);
        var answer = await user.RunClientInAsync(null, ["is", "--question", "Is this a sample?"], shared.Environment);

        var (connections, received) = await listener.StopAsync();
        Assert.True(connections >= 2, $"The client connected {connections} times");
        Assert.Equal("", received);
        Assert.NotEqual(ExitCodes.Success, status.ExitCode);
        Assert.Equal(ExitCodes.BrokerLocked, answer.ExitCode);
        Assert.Contains("your own user", answer.StandardError);
    }

    /// <summary>The same listener under the own account does receive something, so the silence above is the client's.</summary>
    [Fact]
    public async Task The_client_talks_to_a_listener_of_the_own_user()
    {
        await using var user = new BrokerSandbox();
        using var shared = new SharedDirectory();
        using var listener = await ListenerProcess.StartAsync([], shared.SocketPath, shared.RecordFile);

        await user.RunClientInAsync(null, ["status"], shared.Environment);

        Assert.Contains("GET /status", (await listener.StopAsync()).Received);
    }

    /// <summary>A runtime directory in which another user may create the socket.</summary>
    private sealed class SharedDirectory : IDisposable
    {
        private readonly TemporaryDirectory _root = new();

        public SharedDirectory()
        {
            var folder = Directory.CreateDirectory(_root.PathOf("tdkd")).FullName;
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(_root.Root, (UnixFileMode)0b111_101_101);
                File.SetUnixFileMode(folder, (UnixFileMode)0b111_111_111);
            }
        }

        public string SocketPath => _root.PathOf("tdkd", "broker.sock");

        public string RecordFile => _root.PathOf("tdkd", "record");

        public IReadOnlyDictionary<string, string?> Environment =>
            new Dictionary<string, string?> { ["XDG_RUNTIME_DIR"] = _root.Root };

        public void Dispose() => _root.Dispose();
    }
}
