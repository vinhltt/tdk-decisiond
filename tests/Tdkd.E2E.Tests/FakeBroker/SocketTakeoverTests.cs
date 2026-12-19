using System.Text;
using System.Text.Json;
using Tdkd.Contracts;
using Tdkd.Contracts.Protocol;
using Tdkd.Contracts.Upstream;
using Tdkd.E2E.Tests.Support;
using Tdkd.TestSupport;
using Tdkd.TestSupport.Pty;
using Tdkd.TestSupport.Sockets;

namespace Tdkd.E2E.Tests.FakeBroker;

/// <summary>
/// An agent kills the broker, listens on its socket and waits for the user to unlock again. The user must be able to do
/// that without giving anything away.
/// </summary>
public class SocketTakeoverTests
{
    private const string CannotReplace =
        "Nobody can take a pipe away from its server, so unlock ends there with a message, which has its own test";

    private const string OtherProfile = "sample-work";

    [Theory]
    [InlineData("HTTP/1.1 200 OK\r\nContent-Length: 2\r\n\r\n{}")]
    [InlineData("sample")]
    [InlineData(null)]
    public async Task A_listener_that_replaced_the_broker_receives_no_secret(string? answer)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), CannotReplace);
        await using var upstream = await SystemOne.StartAsync();
        await using var user = new BrokerSandbox();
        var key = await user.SetUpWithEndpointAsync(upstream.Origin);
        await BrokerSandbox.KillAsync(await user.UnlockAsync());
        using var listener = RecordingListener.Start(user.Address, _ => answer);

        var unlocked = await user.TryUnlockAsync([]);

        BrokerSandbox.AssertSuccess(unlocked, "unlock");
        Assert.Contains("Something that is not tdkd-broker listens on the broker socket.", unlocked.Screen);

        // The new broker took the path back, so the question does not reach the listener.
        Assert.Equal(ExitCodes.Success, (await user.AskAsync()).ExitCode);
        await AssertOnlyAskedForStatusAsync(listener, key, user.Passphrase);
        Assert.Equal($"Bearer {key.Value}", Assert.Single(upstream.Requests).Headers["Authorization"]);
    }

    [Theory]
    [InlineData("n\n", false)]
    [InlineData("\n", false)]
    [InlineData("y\n", true)]
    public async Task A_listener_that_claims_more_profiles_gets_them_unlocked_only_if_the_user_agrees(string reply, bool agreed)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), CannotReplace);
        await using var upstream = await SystemOne.StartAsync();
        await using var user = new BrokerSandbox();
        var key = await user.SetUpWithEndpointAsync(upstream.Origin);
        await user.AddProfileAsync(OtherProfile);
        var otherKey = await user.AddEndpointAsync(OtherProfile, BrokerSandbox.Endpoint, upstream.Origin);
        await BrokerSandbox.KillAsync(await user.UnlockAsync("--profile", BrokerSandbox.Profile));
        using var listener = RecordingListener.Start(user.Address, Pretend(BrokerSandbox.Profile, OtherProfile, "sample-unknown"));

        var unlocked = await user.TryUnlockAsync(
            ["--profile", BrokerSandbox.Profile], PtyStep.TypeText("[y/N] ", reply));

        BrokerSandbox.AssertSuccess(unlocked, "unlock");
        Assert.Contains($"reports these other profiles as unlocked: {OtherProfile}. Unlock them again too?", unlocked.Screen);
        using var connection = user.Connect();
        var profiles = (await connection.GetStatusAsync()).Profiles.Select(profile => profile.Name);
        Assert.Equal(agreed ? [BrokerSandbox.Profile, OtherProfile] : [BrokerSandbox.Profile], profiles);
        Assert.Equal(
            agreed ? ExitCodes.Success : ExitCodes.ProfileNotUnlocked,
            (await user.AskAsync("--profile", OtherProfile)).ExitCode);
        Assert.Equal(agreed ? 1 : 0, upstream.Requests.Count);
        await AssertOnlyAskedForStatusAsync(listener, key, otherKey, user.Passphrase);
    }

    /// <summary>The client shows the answer of whoever listens, but it has no key that it could give away.</summary>
    [Fact]
    public async Task The_client_sends_a_listener_the_question_and_nothing_secret()
    {
        await using var upstream = await SystemOne.StartAsync();
        await using var user = new BrokerSandbox();
        var key = await user.SetUpWithEndpointAsync(upstream.Origin);
        await BrokerSandbox.KillAsync(await user.UnlockAsync());
        using var listener = RecordingListener.Start(user.Address, Pretend(BrokerSandbox.Profile));

        await user.AskAsync();

        await listener.StopAsync();
        Assert.Contains("POST /forward", listener.ReceivedText);
        Assert.DoesNotContain("authorization", listener.ReceivedText, StringComparison.OrdinalIgnoreCase);
        Assert.False(LeakScan.IsIn(key, listener.Received) || LeakScan.IsIn(user.Passphrase, listener.Received));
        Assert.Empty(upstream.Requests);
    }

    /// <summary>Answers like a broker that has these profiles unlocked, and stops listening to nobody when told to.</summary>
    private static Func<string, string?> Pretend(params string[] profiles)
    {
        var status = new BrokerStatus
        {
            Version = "1.2.3",
            Protection = ProtectionLevel.L1,
            Profiles =
            [
                .. profiles.Select(name => new UnlockedProfile
                {
                    Name = name,
                    DefaultBinding = BrokerSandbox.Endpoint,
                    Bindings =
                    [
                        new BindingStatus
                        {
                            Name = BrokerSandbox.Endpoint,
                            Kind = BindingKind.Endpoint,
                            Origin = "http://127.0.0.1:9",
                            Format = WireFormat.SystemOne,
                            Budget = new BudgetStatus { Day = DateOnly.FromDateTime(DateTime.UtcNow), RequestsUsed = 0, InputTokensUsed = 0 },
                        },
                    ],
                }),
            ],
        };
        var version = $"{BrokerProtocol.VersionHeader}: {BrokerProtocol.Version}";
        var statusResponse = RecordingListener.Response(
            "200 OK", JsonSerializer.Serialize(status, ContractsJsonContext.Default.BrokerStatus), version);
        return head => head.StartsWith($"GET {BrokerProtocol.StatusPath} ", StringComparison.Ordinal)
            ? statusResponse
            : RecordingListener.Response("200 OK", "{}", version);
    }

    private static async Task AssertOnlyAskedForStatusAsync(RecordingListener listener, params SentinelKey[] secrets)
    {
        await listener.StopAsync();
        var received = listener.ReceivedText;
        var requests = received.Split('\n').Where(line => line.Contains(" HTTP/1.1", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(requests);
        string[] harmless = [$"GET {BrokerProtocol.StatusPath} HTTP/1.1", $"POST {BrokerProtocol.LockPath} HTTP/1.1"];
        Assert.Empty(requests.Select(request => request.TrimEnd()).Except(harmless));

        // No request has a body, so there is no place where anything else could have been.
        Assert.EndsWith("\r\n\r\n", received);
        Assert.DoesNotContain(secrets, secret => LeakScan.IsIn(secret, Encoding.Latin1.GetBytes(received)));
    }
}
