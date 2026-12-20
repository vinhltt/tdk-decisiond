using Tdkd.Broker.Daemon;
using Tdkd.Contracts.Protocol;
using Tdkd.TestSupport.Sockets;

namespace Tdkd.Broker.Tests.Daemon;

/// <summary>What a broker command makes of the program that has the address.</summary>
public sealed class RunningBrokerTests
{
    private const string Budget = """{"day":"2026-12-17","requests_used":0,"input_tokens_used":0}""";
    private const string Binding = $$"""{"name":"sample-gw","kind":"endpoint","origin":"http://127.0.0.1:9","format":"systemone","budget":{{Budget}}}""";

    public RunningBrokerTests() => BrokerWorld.RequireSystem();

    [Theory]
    [InlineData("""[{"name":"sample-dev","bindings":[BINDING]}]""", ListenerKind.Broker)]
    [InlineData("[]", ListenerKind.Broker)]
    [InlineData("null", ListenerKind.Stranger)]
    [InlineData("[null]", ListenerKind.Stranger)]
    [InlineData("""[{"name":null,"bindings":[]}]""", ListenerKind.Stranger)]
    [InlineData("""[{"name":"sample-dev","bindings":null}]""", ListenerKind.Stranger)]
    [InlineData("""[{"name":"sample-dev","bindings":[null]}]""", ListenerKind.Stranger)]
    [InlineData("""[{"name":"sample-dev","bindings":[{"name":"sample-gw"}]}]""", ListenerKind.Stranger)]
    public async Task Only_a_complete_status_comes_from_a_broker(string profiles, object expected)
    {
        await using var world = new BrokerWorld();
        using var listener = world.Occupy(_ => Status(profiles));

        var found = await RunningBroker.FindAsync(BrokerChannel.ForUser(world.User), TimeSpan.FromSeconds(10));

        Assert.Equal(expected, found.Kind);
        Assert.Equal(found.Kind == ListenerKind.Broker, found.Status is not null);
    }

    [Fact]
    public async Task A_listener_with_an_incomplete_status_is_replaced_like_any_other_program()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Nobody can take a pipe away from its server, which has its own test");
        await using var world = new BrokerWorld();
        using var listener = world.Occupy(_ => Status("[null]"));

        var broker = await world.UnlockAsync(world.Vault(() => [world.ProfileFor("http://127.0.0.1:9")]));

        Assert.Single((await broker.StatusAsync()).Profiles);
        Assert.Contains(broker.Terminal.Shown, line => line.StartsWith("Something that is not tdkd-broker listens"));
    }

    private static string Status(string profiles) => RecordingListener.Response(
        "200 OK",
        $$"""{"version":"1.2.3","protection":"L1","profiles":{{profiles.Replace("BINDING", Binding, StringComparison.Ordinal)}}}""",
        $"{BrokerProtocol.VersionHeader}: {BrokerProtocol.Version}");
}
