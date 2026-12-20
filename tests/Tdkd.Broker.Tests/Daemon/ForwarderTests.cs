using System.Diagnostics;
using System.IO.Pipelines;
using System.Text;
using Tdkd.Broker.Daemon;
using Tdkd.Contracts.Protocol;
using Tdkd.Contracts.Upstream;
using Tdkd.TestSupport;
using Tdkd.TestSupport.Upstream;
using Tdkd.Vault.Payload;

namespace Tdkd.Broker.Tests.Daemon;

/// <summary>How a call ends when its client leaves, when the keys are wiped, and when both happen.</summary>
public sealed class ForwarderTests : IAsyncLifetime
{
    private const string Body = """{"model":"sample-1","state":"sample"}""";

    /// <summary>Far below the time the upstream takes, and far above what a machine under load needs to notice.</summary>
    private static readonly TimeSpan AtOnce = TimeSpan.FromSeconds(5);

    private static readonly BudgetKey Binding = new("sample-dev", "sample-gw");

    private readonly CancellationTokenSource _clientGone = new();
    private readonly RecordedAudit _audit = new();
    private readonly ObservedLedger _ledger = new();
    private readonly KeyStore _keys = new();
    private readonly FakeListener _listener = new();
    private readonly KeyUse _keyUse;
    private FakeUpstream _upstream = null!;

    public ForwarderTests() =>
        _keyUse = new KeyUse(_keys, _listener, DaemonPolicy.ForUser(TimeSpan.FromHours(12)), TimeProvider.System);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => _upstream = await FakeUpstream.StartAsync();

    public async ValueTask DisposeAsync()
    {
        await _keyUse.DisposeAsync();
        _keys.Dispose();
        _clientGone.Dispose();
        await _upstream.DisposeAsync();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_end_of_the_keys_ends_a_call_whose_client_still_waits(bool hasKey)
    {
        AnswerAfter(TimeSpan.FromMinutes(1));
        var call = await SendAsync(hasKey);

        EndKeys();

        var outcome = await call.WaitAsync(AtOnce, Token);
        AssertEndedWithTheKeys(outcome);
    }

    [Fact]
    public async Task After_its_client_left_a_call_goes_on_until_the_answer()
    {
        AnswerAfter(TimeSpan.FromSeconds(1));
        var call = await SendAsync();

        await _clientGone.CancelAsync();

        var outcome = await call.WaitAsync(AtOnce, Token);
        Assert.Equal((true, 0), (outcome.ClientGone, outcome.Body.Length));
        Assert.Equal(7, _ledger.GetUsage(Binding).InputTokens);
        var entry = Assert.Single(_audit.Entries);
        Assert.Equal(("client_gone", 200, 7), (entry.Error, entry.UpstreamStatus, entry.InputTokens));
    }

    [Fact]
    public async Task The_end_of_the_keys_ends_the_reading_for_a_client_that_left()
    {
        AnswerAfter(TimeSpan.FromMinutes(1));
        var call = await SendAsync();
        await _clientGone.CancelAsync();
        await Task.Delay(300, Token);
        Assert.False(call.IsCompleted, "The call ended with its client, so nobody knows what it cost");

        EndKeys();

        AssertEndedWithTheKeys(await call.WaitAsync(AtOnce, Token));
    }

    [Fact]
    public async Task The_end_of_the_keys_counts_when_both_happen_together()
    {
        AnswerAfter(TimeSpan.FromMinutes(1));
        var call = await SendAsync();

        EndKeys();
        await _clientGone.CancelAsync();

        AssertEndedWithTheKeys(await call.WaitAsync(AtOnce, Token));
    }

    [Fact]
    public async Task An_answer_that_is_complete_when_the_keys_end_counts_and_is_not_passed_on()
    {
        AnswerAfter(TimeSpan.Zero);
        _ledger.TokensReported = EndKeys;

        var outcome = await ForwardAsync(hasKey: false, new MemoryStream(Encoding.UTF8.GetBytes(Body)));

        AssertEndedWithTheKeys(outcome, usedTokens: 7, upstreamStatus: 200);
    }

    /// <summary>The keys are gone a moment before the signal says so.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Without_the_signal_the_missing_keys_are_the_reason_as_well(bool isSent)
    {
        AnswerAfter(TimeSpan.Zero);
        _ledger.RequestCounted = isSent ? null : _keys.Dispose;
        _ledger.TokensReported = isSent ? _keys.Dispose : null;

        var outcome = await ForwardAsync(hasKey: true, new MemoryStream(Encoding.UTF8.GetBytes(Body)));

        AssertEndedWithTheKeys(outcome, usedTokens: isSent ? 7 : 0, upstreamStatus: isSent ? 200 : null);
        Assert.Equal(isSent ? 1 : 0, _upstream.Requests.Count);
    }

    [Fact]
    public async Task Only_an_answer_that_is_there_is_recorded_as_withheld()
    {
        _upstream.Respond = request => new FakeResponse(400, $"You sent {request.Headers["Authorization"]}");

        var outcome = await ForwardAsync(hasKey: true, new MemoryStream(Encoding.UTF8.GetBytes(Body)));

        Assert.Equal((BrokerErrorCodes.UpstreamResponseWithheld, false), (outcome.Error, outcome.KeysWiped));
        var entry = Assert.Single(_audit.Entries);
        Assert.Equal((BrokerErrorCodes.UpstreamResponseWithheld, 400), (entry.Error, entry.UpstreamStatus));
    }

    [Fact]
    public async Task The_end_of_the_keys_ends_a_call_whose_client_is_still_sending()
    {
        var sending = new Pipe();
        await sending.Writer.WriteAsync("{"u8.ToArray(), Token);
        var call = ForwardAsync(hasKey: true, sending.Reader.AsStream());

        EndKeys();

        AssertEndedWithTheKeys(await call.WaitAsync(AtOnce, Token), usedTokens: 0, requests: 0);
        Assert.Empty(_upstream.Requests);
    }

    /// <summary>
    /// The first look is taken when the request arrives. Its client can send the body long after that, and this is the last
    /// moment before the key goes out.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_body_that_comes_after_the_address_was_lost_gets_no_key(bool hasKey)
    {
        var sending = new Pipe();
        var call = ForwardAsync(hasKey, sending.Reader.AsStream());

        _listener.IsReachable = false;
        await sending.Writer.WriteAsync(Encoding.UTF8.GetBytes(Body), Token);
        await sending.Writer.CompleteAsync();

        AssertEndedWithTheKeys(await call.WaitAsync(AtOnce, Token), usedTokens: 0);
        Assert.Empty(_upstream.Requests);
        Assert.Equal(BrokerDaemon.StoppedByLostAddress, await _keyUse.StopReason.WaitAsync(AtOnce, Token));
    }

    /// <param name="usedTokens">One for each byte of the request, as long as the upstream did not say.</param>
    /// <param name="upstreamStatus">Null when the upstream had not answered yet.</param>
    private void AssertEndedWithTheKeys(
        ForwardOutcome outcome, long usedTokens = 37, long requests = 1, int? upstreamStatus = null)
    {
        Assert.Equal((true, false, null), (outcome.KeysWiped, outcome.ClientGone, outcome.Error));
        Assert.Empty(outcome.Body);
        var entry = Assert.Single(_audit.Entries);
        Assert.Equal(("keys_wiped", upstreamStatus), (entry.Error, entry.UpstreamStatus));
        Assert.Equal((requests, usedTokens), (_ledger.GetUsage(Binding).Requests, _ledger.GetUsage(Binding).InputTokens));
    }

    private void AnswerAfter(TimeSpan delay) =>
        _upstream.Respond = _ => new FakeResponse(200, """{"usage":{"input_tokens":7}}""") { Delay = delay };

    private void EndKeys() => _keyUse.Wipe();

    /// <summary>Starts a call and returns once the upstream has the request.</summary>
    private async Task<Task<ForwardOutcome>> SendAsync(bool hasKey = true)
    {
        var call = ForwardAsync(hasKey, new MemoryStream(Encoding.UTF8.GetBytes(Body)));
        var patience = Stopwatch.StartNew();
        while (_upstream.Requests.Count == 0)
        {
            Assert.False(call.IsCompleted || patience.Elapsed > AtOnce, "The upstream never got the request");
            await Task.Delay(5, Token);
        }

        return call;
    }

    private async Task<ForwardOutcome> ForwardAsync(bool hasKey, Stream body)
    {
        var key = SentinelKey.Create();
        using var payload = new VaultPayload();
        var profile = new VaultProfile { Name = Binding.Profile };
        profile.Bindings.Add(new VaultBinding
        {
            Name = Binding.Binding,
            Endpoint = new VaultEndpoint
            {
                Origin = UpstreamOrigin.Parse(_upstream.Origin), Format = WireFormat.SystemOne, Auth = AuthHeader.Bearer,
            },
            Key = hasKey ? new StoredKey(key.Bytes, "sk-sample-…0000") : null,
            Budget = new BudgetLimit(null, 1000),
        });
        payload.Profiles.Add(profile);
        if (hasKey)
        {
            _keys.Add(Binding, AuthHeaderText.Create(AuthHeader.Bearer, key.Bytes));
        }

        var routes = RouteTable.Freeze(payload, [Binding.Profile]);
        using var clients = new UpstreamClients(routes, () => [], ForwardLimits.Default);
        var forwarder = new Forwarder(
            routes, _keys, clients, _ledger, _audit, ForwardLimits.Default, TimeProvider.System, "0.0.0",
            DaemonPolicy.ForService);
        return await forwarder.ForwardAsync(
            new ForwardCall(Binding.Profile, Binding.Binding, "POST", "/v1/systemone", null),
            body, null, _clientGone.Token, _keyUse);
    }

    /// <summary>
    /// Tells a test when a request is about to be sent, and when its answer was read, which is the last moment before that is
    /// passed on.
    /// </summary>
    private sealed class ObservedLedger : IBudgetLedger
    {
        private readonly InMemoryBudgetLedger _inner = new(TimeProvider.System);

        public Action? RequestCounted { get; set; }

        public Action? TokensReported { get; set; }

        public CountedRequest? TryCountRequest(BudgetKey key, BudgetLimit limit, long expectedTokens)
        {
            var counted = _inner.TryCountRequest(key, limit, expectedTokens);
            RequestCounted?.Invoke();
            return counted;
        }

        public void SetInputTokens(CountedRequest request, long tokens)
        {
            _inner.SetInputTokens(request, tokens);
            TokensReported?.Invoke();
        }

        public BudgetUsage GetUsage(BudgetKey key) => _inner.GetUsage(key);

        public void Restore(BudgetKey key, BudgetUsage usage) => _inner.Restore(key, usage);
    }

    private sealed class RecordedAudit : IAuditLog
    {
        public List<AuditEntry> Entries { get; } = [];

        public void Write(AuditEntry entry) => Entries.Add(entry);
    }
}
