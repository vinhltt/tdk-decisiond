using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Tdkd.Broker.Daemon;

namespace Tdkd.Broker.Tests.Daemon;

/// <summary>The rules that the daemon and everything that works with a key rely on.</summary>
public sealed class KeyUseTests : IAsyncDisposable
{
    private readonly ManualClock _clock = new(new DateTimeOffset(2026, 12, 17, 8, 0, 0, TimeSpan.Zero));
    private readonly KeyStore _keys = new();
    private readonly FakeListener _listener = new();
    private readonly KeyUse _use;

    public KeyUseTests() => _use = new KeyUse(_keys, _listener, DaemonPolicy.ForUser(TimeSpan.FromHours(12)), _clock);

    public ValueTask DisposeAsync() => _use.DisposeAsync();

    /// <summary>That is also the case for a request whose client has gone while its answer is still being read.</summary>
    [Fact]
    public async Task The_keys_count_as_unused_only_when_the_last_work_has_ended()
    {
        Assert.True(_use.TryBegin());
        Assert.True(_use.TryBegin());
        _use.End();

        _use.Stop("sample");

        Assert.True(_keys.IsWiped);
        Assert.True(_use.Ended.IsCancellationRequested);
        Assert.Equal("sample", await _use.StopReason);
        Assert.False(_use.Unused.IsCompleted);
        Assert.False(_use.TryBegin());
        _use.End();
        await _use.Unused.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Whatever_waits_for_an_upstream_is_canceled_with_the_keys()
    {
        var waiting = Task.Delay(Timeout.InfiniteTimeSpan, _use.Ended);

        _use.Wipe();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => waiting.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        Assert.True(_use.Unused.IsCompleted);
        Assert.False(_use.StopReason.IsCompleted, "Only Stop ends the broker, so that the answer to a lock still goes out");
    }

    [Fact]
    public async Task The_first_reason_to_stop_is_the_one_that_counts()
    {
        _use.Stop("sample");
        _listener.IsReachable = false;

        Assert.False(_use.IsAllowed());
        _clock.Advance(TimeSpan.FromHours(13));

        Assert.Equal("sample", await _use.StopReason);
    }

    [Fact]
    public async Task A_service_has_no_time_limit_and_its_address_is_not_checked()
    {
        using var keys = new KeyStore();
        await using var service = new KeyUse(keys, new FakeListener { IsReachable = false }, DaemonPolicy.ForService, _clock);

        _clock.Advance(TimeSpan.FromDays(365));

        Assert.Null(service.ExpiresAt);
        Assert.True(service.TryBegin());
        Assert.False(keys.IsWiped);
    }

    private sealed class FakeListener : IBrokerListener
    {
        public bool IsReachable { get; set; } = true;

        public void AddTo(IWebHostBuilder server, Action<ListenOptions> configure) => throw new NotSupportedException();

        public void HandOver() => throw new NotSupportedException();

        public BrokerPeer? Admit(ConnectionContext connection) => throw new NotSupportedException();

        public void Release() => throw new NotSupportedException();

        public void Dispose()
        {
        }
    }
}
