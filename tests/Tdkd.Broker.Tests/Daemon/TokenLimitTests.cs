using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Tdkd.Broker.Daemon;
using Tdkd.Contracts.Protocol;
using Tdkd.TestSupport.Sockets;
using Tdkd.TestSupport.Upstream;
using Tdkd.Vault.Payload;

namespace Tdkd.Broker.Tests.Daemon;

/// <summary>
/// The daily limit of input tokens. The real number is known only after the answer, so one token for each byte of the
/// request is counted until then.
/// </summary>
public sealed class TokenLimitTests
{
    private const int Booked = 100;

    private static readonly string Body = CreateBody();

    public TokenLimitTests() => BrokerWorld.RequireSystem();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Requests_that_arrive_together_cannot_pass_the_limit_together()
    {
        await using var upstream = await FakeUpstream.StartAsync();
        upstream.Respond = _ => Answer(Booked) with { Delay = TimeSpan.FromMilliseconds(200) };
        await using var world = new BrokerWorld();
        var broker = await UnlockAsync(world, upstream.Origin, limit: 250);

        var answers = await Task.WhenAll(Enumerable.Range(0, 60).Select(_ => broker.ForwardAsync(Body)));

        Assert.Equal(3, answers.Count(answer => answer.Status == 200));
        Assert.Equal(57, answers.Count(answer => answer.Error == BrokerErrorCodes.BudgetExhausted));
        Assert.Equal(3, upstream.Requests.Count);
        Assert.Equal((3, 300), await UsedAsync(broker));
    }

    [Fact]
    public async Task What_an_answer_cost_counts_although_its_client_is_gone()
    {
        await using var upstream = await FakeUpstream.StartAsync();
        upstream.Respond = _ => Answer(1000) with { Delay = TimeSpan.FromMilliseconds(500) };
        await using var world = new BrokerWorld();
        var broker = await UnlockAsync(world, upstream.Origin, limit: 1000);

        await AskAndLeaveAsync(world, upstream);
        var entry = await NextEntryAsync(world);

        Assert.Equal((1, 1000), await UsedAsync(broker));
        Assert.Equal(("client_gone", "reported"), (Text(entry, "error"), Text(entry, "usage")));
        Assert.Equal((200, 1000), (Number(entry, "upstream_status"), Number(entry, "input_tokens")));
        Assert.Equal(BrokerErrorCodes.BudgetExhausted, (await broker.ForwardAsync(Body)).Error);
        Assert.Single(upstream.Requests);
    }

    [Fact]
    public async Task Without_a_token_limit_a_client_that_leaves_ends_its_request()
    {
        await using var upstream = await FakeUpstream.StartAsync();
        upstream.Respond = _ => Answer(1000) with { Delay = TimeSpan.FromSeconds(30) };
        await using var world = new BrokerWorld();
        var broker = await UnlockAsync(world, upstream.Origin, limit: null);

        await AskAndLeaveAsync(world, upstream);
        var entry = await NextEntryAsync(world);

        Assert.Equal("client_gone", Text(entry, "error"));
        Assert.False(entry.TryGetProperty("upstream_status", out _));
        Assert.Equal((1, 0), await UsedAsync(broker));
    }

    /// <summary>The broker would otherwise stay alive for an answer that it cannot pass on to anybody.</summary>
    [Fact]
    public async Task A_lock_ends_the_reading_for_a_client_that_is_gone()
    {
        await using var upstream = await FakeUpstream.StartAsync();
        upstream.Respond = _ => Answer(1000) with { Delay = TimeSpan.FromSeconds(30) };
        await using var world = new BrokerWorld();
        var broker = await UnlockAsync(world, upstream.Origin, limit: 1000);
        await AskAndLeaveAsync(world, upstream);
        await Task.Delay(300, Token);
        Assert.Single(world.AuditEntries);

        await broker.LockAsync();

        await broker.Run.WaitAsync(BrokerDaemon.DrainTime / 2, Token);
        Assert.Equal(
            ["started", $"forward {BrokerErrorCodes.UpstreamResponseWithheld}", "stopped lock"],
            world.AuditEntries.Select(entry => $"{Text(entry, "event")} {Text(entry, "error")}".Trim()));
    }

    /// <summary>It gets no answer, so that it asks again and finds the next broker, or that there is none.</summary>
    [Fact]
    public async Task A_lock_ends_the_waiting_of_a_client_that_is_still_there()
    {
        await using var upstream = await FakeUpstream.StartAsync();
        upstream.Respond = _ => Answer(1000) with { Delay = TimeSpan.FromSeconds(30) };
        await using var world = new BrokerWorld();
        var broker = await UnlockAsync(world, upstream.Origin, limit: 1000);
        var waiting = broker.ForwardAsync(Body);
        while (upstream.Requests.Count == 0)
        {
            await Task.Delay(5, Token);
        }

        await broker.LockAsync();

        await Assert.ThrowsAnyAsync<HttpRequestException>(() => waiting.WaitAsync(BrokerDaemon.DrainTime / 2, Token));
        await broker.Run.WaitAsync(BrokerDaemon.DrainTime / 2, Token);
        Assert.Equal(
            ["started", $"forward {BrokerErrorCodes.UpstreamResponseWithheld}", "stopped lock"],
            world.AuditEntries.Select(entry => $"{Text(entry, "event")} {Text(entry, "error")}".Trim()));
    }

    /// <summary>The provider may have answered, and charged for it, in each of these cases.</summary>
    [Theory]
    [InlineData("timeout", BrokerErrorCodes.UpstreamTimeout)]
    [InlineData("answer too large", BrokerErrorCodes.UpstreamResponseTooLarge)]
    [InlineData("no count", null)]
    [InlineData("a count that cannot be read", null)]
    [InlineData("redirect", null)]
    [InlineData("cut before the answer", BrokerErrorCodes.UpstreamUnreachable)]
    [InlineData("cut in the answer", BrokerErrorCodes.UpstreamUnreachable)]
    public async Task Where_the_real_number_stays_unknown_the_booked_one_counts(string ending, string? error)
    {
        await using var upstream = await FakeUpstream.StartAsync();
        upstream.Respond = _ => ending switch
        {
            "timeout" => Answer(5) with { Delay = TimeSpan.FromSeconds(30) },
            "answer too large" => new FakeResponse(200, new string('x', 100_000)),
            "a count that cannot be read" => new FakeResponse(200, """{"usage":{"input_tokens":5},"\ud800":1}"""),
            "redirect" => new FakeResponse(307, ""),
            _ => new FakeResponse(200, """{"answers":{}}"""),
        };
        var origin = ending switch
        {
            "cut before the answer" => StartCuttingServer(""),
            "cut in the answer" => StartCuttingServer("HTTP/1.1 200 OK\r\nContent-Length: 1000\r\n\r\npartial"),
            _ => upstream.Origin,
        };
        await using var world = new BrokerWorld();
        var broker = await UnlockAsync(
            world, origin, limit: 1000, timeout: TimeSpan.FromMilliseconds(ending == "timeout" ? 500 : 10_000));

        var answer = await broker.ForwardAsync(Body);

        Assert.Equal(error, answer.Error);
        Assert.Equal((1, Booked), await UsedAsync(broker));
        Assert.Equal(error, Text(world.AuditEntries[1], "error"));
    }

    [Theory]
    [InlineData("unreachable", BrokerErrorCodes.UpstreamUnreachable, 0)]
    [InlineData("tls", BrokerErrorCodes.UpstreamTlsFailed, 0)]
    [InlineData("400", null, 0)]
    [InlineData("429", null, 0)]
    [InlineData("500", null, 0)]
    [InlineData("400 with a count", null, 5)]
    public async Task A_request_that_failed_costs_only_what_the_provider_reports(string ending, string? error, long used)
    {
        using var authority = new TestCertificateAuthority();
        using var otherAuthority = new TestCertificateAuthority();
        using var certificate = authority.IssueServerCertificate();
        await using var upstream = await FakeUpstream.StartAsync(ending == "tls" ? certificate : null);
        upstream.Respond = _ => new FakeResponse(
            ending == "tls" ? 200 : int.Parse(ending[..3]),
            ending.EndsWith("count", StringComparison.Ordinal) ? """{"usage":{"input_tokens":5}}""" : """{"error":"sample"}""");
        await using var world = new BrokerWorld();
        var broker = await UnlockAsync(
            world,
            ending == "unreachable" ? $"http://127.0.0.1:{FreePort()}" : upstream.Origin,
            limit: 1000,
            caPem: ending == "tls" ? otherAuthority.CertificatePem : null);

        var answer = await broker.ForwardAsync(Body);

        Assert.Equal(error, answer.Error);
        Assert.Equal((1, used), await UsedAsync(broker));
    }

    [Fact]
    public async Task An_answer_that_is_withheld_still_costs_what_it_reports()
    {
        await using var upstream = await FakeUpstream.StartAsync();
        await using var world = new BrokerWorld();
        upstream.Respond = _ => new FakeResponse(200, $$$"""{"error":"{{{world.Key.Value}}}","usage":{"input_tokens":5}}""");
        var broker = await UnlockAsync(world, upstream.Origin, limit: 1000);

        var answer = await broker.ForwardAsync(Body);

        Assert.Equal(BrokerErrorCodes.UpstreamResponseWithheld, answer.Error);
        Assert.Equal((1, 5), await UsedAsync(broker));
    }

    [Fact]
    public async Task Tokens_of_a_request_from_before_midnight_leave_the_new_day_alone()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 17, 23, 59, 0, TimeSpan.Zero));
        await using var upstream = await FakeUpstream.StartAsync();
        upstream.Respond = _ =>
        {
            clock.Advance(TimeSpan.FromMinutes(1));
            return Answer(70);
        };
        await using var world = new BrokerWorld();
        var broker = await UnlockAsync(world, upstream.Origin, limit: 1000, clock: clock);

        Assert.Equal(200, (await broker.ForwardAsync(Body)).Status);
        Assert.Equal((0, 0), await UsedAsync(broker));

        Assert.Equal(200, (await broker.ForwardAsync(Body)).Status);
        Assert.Equal((1, 70), await UsedAsync(broker));
    }

    private static Task<RunningTestBroker> UnlockAsync(
        BrokerWorld world, string origin, long? limit, TimeSpan? timeout = null, string? caPem = null, TimeProvider? clock = null) =>
        world.UnlockAsync(
            world.Vault(() => [world.ProfileFor(origin, caPem: caPem, budget: new BudgetLimit(null, limit))]),
            adjust: environment => environment with
            {
                Limits = environment.Limits with { UpstreamTimeout = timeout ?? environment.Limits.UpstreamTimeout },
                Clock = clock ?? environment.Clock,
            });

    private static FakeResponse Answer(long inputTokens) =>
        new(200, $$$"""{"answers":{},"usage":{"input_tokens":{{{inputTokens}}}}}""");

    private static async Task<(long Requests, long InputTokens)> UsedAsync(RunningTestBroker broker)
    {
        var budget = (await broker.StatusAsync()).Profiles[0].Bindings[0].Budget;
        return (budget.RequestsUsed, budget.InputTokensUsed);
    }

    /// <summary>Sends a request and closes the connection as soon as the upstream has it.</summary>
    private static async Task AskAndLeaveAsync(BrokerWorld world, FakeUpstream upstream)
    {
        var before = upstream.Requests.Count;
        using var request = new HttpRequestMessage(HttpMethod.Post, BrokerProtocol.ForwardPath)
        {
            Headers =
            {
                { BrokerProtocol.VersionHeader, BrokerProtocol.Version },
                { BrokerProtocol.ProfileHeader, BrokerWorld.Profile },
                { BrokerProtocol.BindingHeader, BrokerWorld.Endpoint },
                { BrokerProtocol.UpstreamMethodHeader, "POST" },
                { BrokerProtocol.UpstreamPathHeader, BrokerWorld.Path },
            },
            Content = new StringContent(Body),
        };
        using var leaves = CancellationTokenSource.CreateLinkedTokenSource(Token);
        using var client = LocalAddress.CreateClient(world.Address);
        var sending = client.SendAsync(request, leaves.Token);
        while (upstream.Requests.Count == before)
        {
            Assert.False(sending.IsCompleted, "The request ended before the upstream had it");
            await Task.Delay(5, Token);
        }

        await leaves.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sending);
    }

    /// <summary>Waits for the line of the first call, which is written once the call is over.</summary>
    private static async Task<JsonElement> NextEntryAsync(BrokerWorld world)
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(Token);
        patience.CancelAfter(TimeSpan.FromSeconds(10));
        while (world.AuditEntries.Count < 2)
        {
            await Task.Delay(20, patience.Token);
        }

        return world.AuditEntries[1];
    }

    private static string? Text(JsonElement entry, string property) =>
        entry.TryGetProperty(property, out var value) ? value.GetString() : null;

    private static long? Number(JsonElement entry, string property) =>
        entry.TryGetProperty(property, out var value) ? value.GetInt64() : null;

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    /// <summary>An upstream that reads each request and closes the connection after <paramref name="answer"/>.</summary>
    private static string StartCuttingServer(string answer)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        _ = Task.Run(async () =>
        {
            using (listener)
            {
                while (true)
                {
                    using var connection = await listener.AcceptTcpClientAsync(Token);
                    var stream = connection.GetStream();
                    _ = await stream.ReadAsync(new byte[4096], Token);
                    await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes(answer), Token);
                }
            }
        });
        return $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}";
    }

    private static string CreateBody()
    {
        const string start = """{"model":"sample-1","state":""" + "\"";
        const string end = "\"}";
        return start + new string('x', Booked - start.Length - end.Length) + end;
    }
}
