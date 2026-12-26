using Tdkd.Client.Tests.Transport;
using Tdkd.Client.Transport;
using Tdkd.Contracts;
using Tdkd.Contracts.Protocol;
using Tdkd.TestSupport.Upstream;

namespace Tdkd.Client.Tests;

/// <summary>One way to reach each exit code of the client, so that a code without behavior cannot go unnoticed.</summary>
public sealed class ClientExitCodeTests : IDisposable
{
    // A signal ends the whole process, so StopSignalTests covers these with a process of their own. A part of a batch needs
    // several questions, which BatchCommandTests asks.
    private static readonly int[] CoveredElsewhere = [ExitCodes.Interrupted, ExitCodes.Terminated, ExitCodes.BatchIncomplete];

    private static readonly Dictionary<int, Action<ClientHarness, FakeBroker>> Situations = new()
    {
        [ExitCodes.Success] = (_, _) => { },
        [ExitCodes.InvalidUsage] = (_, broker) => broker.Forward = _ => FakeBroker.Error(BrokerErrorCodes.InvalidRequest),
        [ExitCodes.BrokerLocked] = (client, _) => client.Trust = new BrokerTrust(ClientHarness.CurrentUser + 1, null),
        [ExitCodes.ProfileNotUnlocked] = (client, _) => client.Variables["TDKD_PROFILE"] = "sample-other",
        [ExitCodes.ProfileInvalid] = (client, _) =>
        {
            client.Variables.Clear();
            client.WriteProjectFile("{}");
        },
        [ExitCodes.BudgetExhausted] = (_, broker) => broker.Forward = _ => FakeBroker.Error(BrokerErrorCodes.BudgetExhausted),
        [ExitCodes.NotAllowed] = (_, broker) => broker.Forward = _ => FakeBroker.Error(BrokerErrorCodes.ModelNotAllowed),
        [ExitCodes.UpstreamFailed] = (_, broker) => broker.Forward = _ => new FakeResponse(500, "{}"),
        [ExitCodes.UpstreamAuthRejected] = (_, broker) => broker.Forward = _ => new FakeResponse(402, "{}"),
        [ExitCodes.UpstreamRequestRejected] = (_, broker) => broker.Forward = _ => new FakeResponse(400, "{}"),
        [ExitCodes.ModelRefused] = (_, broker) =>
            broker.Forward = _ => new FakeResponse(200, """{"answers":{"answer":{"type":"refusal"}}}"""),
        [ExitCodes.ProtocolMismatch] = (_, broker) => broker.ProtocolVersion = "2",
        [ExitCodes.InternalError] = (_, broker) => broker.Forward = _ => FakeBroker.Error(BrokerErrorCodes.InternalError),
    };

    private readonly ClientHarness _client = new();

    public static TheoryData<int> ClientCodes =>
        [.. ExitCodes.All.Where(code => code.UsedBy.HasFlag(ExitCodeUser.Client)).Select(code => code.Code).Except(CoveredElsewhere)];

    public void Dispose() => _client.Dispose();

    [Theory]
    [MemberData(nameof(ClientCodes))]
    public async Task Every_code_of_the_client_has_a_situation_that_returns_it(int exitCode)
    {
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);
        _client.Variables["TDKD_PROFILE"] = "sample-dev";
        Situations[exitCode](_client, broker);

        var result = _client.Run("is", "--question", "Sample?");

        Assert.Equal(exitCode, result.ExitCode);
        Assert.Equal(exitCode == ExitCodes.Success, result.Error.Length == 0);
        Assert.Equal(exitCode != ExitCodes.Success, result.Output.Length == 0);
    }
}
