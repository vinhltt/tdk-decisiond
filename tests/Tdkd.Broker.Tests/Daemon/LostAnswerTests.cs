using System.Text;
using Tdkd.Broker.Daemon;
using Tdkd.Contracts;
using Tdkd.Contracts.Protocol;
using Tdkd.TestSupport.Sockets;
using Tdkd.TestSupport.Upstream;

namespace Tdkd.Broker.Tests.Daemon;

/// <summary>
/// What the broker program says about another broker when an answer of that one is lost. A pipe of Windows drops what its client
/// has not read yet when the server closes it, so a broker that agreed to stop waits a moment for its caller to read the answer.
/// One that reads later can still lose it.
/// </summary>
public sealed class LostAnswerTests : IAsyncDisposable
{
    private const string Lock = $"POST {BrokerProtocol.LockPath} ";
    private const string Status = $"GET {BrokerProtocol.StatusPath} ";

    /// <summary>HTTP on .NET asks this many times by itself when a connection ends without an answer.</summary>
    private const int AttemptsOfOneCall = 4;

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    /// <summary>Longer than a broker takes to stop, and well within the time it gives its caller to read.</summary>
    private static readonly TimeSpan LateRead = TimeSpan.FromMilliseconds(250);

    private readonly BrokerWorld _world = new();

    public ValueTask DisposeAsync() => _world.DisposeAsync();

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private IBrokerChannel Address => BrokerChannel.ForUser(_world.User);

    /// <summary>On Windows the answer is gone by then. Elsewhere the system still delivers it.</summary>
    [Fact]
    public async Task A_broker_that_has_ended_before_its_answer_is_read_has_stopped()
    {
        var broker = await UnlockAsync();
        var channel = new TestChannel(Address, Lock, async (connection, buffer) =>
        {
            await broker.Run.WaitAsync(Patience, Cancellation);
            return await HearAsync(connection, buffer);
        });

        Assert.Equal(StopOutcome.Stopped, await RunningBroker.StopAsync(channel, Patience));

        Assert.False(_world.IsAddressTaken);
    }

    /// <summary>A free address shows that the broker has stopped only where nobody else can free it.</summary>
    [Theory]
    [InlineData(false, false, StopOutcome.Stopped)]
    [InlineData(true, false, StopOutcome.Stopped)]
    [InlineData(false, true, StopOutcome.Unconfirmed)]
    public async Task The_address_decides_when_the_answer_to_the_lock_is_lost(bool breaks, bool canReplaceListener, object expected)
    {
        var broker = await UnlockAsync();
        var channel = new TestChannel(Address, Lock, LoseAnswer(breaks)) { CanReplaceListener = canReplaceListener };

        Assert.Equal(expected, await RunningBroker.StopAsync(channel, Patience));

        Assert.False(_world.IsAddressTaken);
        Assert.Equal(ExitCodes.Success, await broker.Run.WaitAsync(Patience, Cancellation));
        Assert.Equal("lock", _world.AuditEntries[^1].GetProperty("error").GetString());
    }

    [Fact]
    public async Task A_second_unlock_goes_on_when_the_answer_to_the_lock_is_lost()
    {
        var first = await UnlockAsync();
        var channel = new TestChannel(Address, Lock, LoseAnswer());

        var second = await UnlockAsync(channel);

        Assert.Equal(ExitCodes.Success, await first.Run);
        Assert.Single((await second.StatusAsync()).Profiles);
        Assert.DoesNotContain("did not stop", second.Terminal.Screen);
    }

    /// <summary>The broker that takes over then goes on from what it read before.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_last_status_that_is_cut_off_or_lost_costs_no_count(bool isLost)
    {
        await using var upstream = await FakeUpstream.StartAsync();
        var first = await UnlockAsync(origin: upstream.Origin);
        Assert.Equal(200, (await first.ForwardAsync()).Status);
        string? heard = null;
        var channel = new TestChannel(Address, Lock, async (connection, buffer) =>
        {
            if (heard is not null)
            {
                return 0;
            }

            if (isLost)
            {
                // What the client of a pipe finds when it reads only after the broker has gone.
                await first.Run.WaitAsync(Patience, Cancellation);
                heard = "";
                return 0;
            }

            var count = await HearAsync(connection, buffer);
            heard = Encoding.ASCII.GetString(buffer.Span[..count]);

            // The head and the first byte of the status, as far as they came.
            var head = buffer.Span[..count].IndexOf("\r\n\r\n"u8);
            return head < 0 ? count : Math.Min(head + 5, count);
        });

        var second = await UnlockAsync(channel, upstream.Origin);

        Assert.NotNull(heard);
        if (!isLost)
        {
            Assert.StartsWith("HTTP/1.1 200", heard, StringComparison.Ordinal);
        }

        Assert.Equal(ExitCodes.Success, await first.Run.WaitAsync(Patience, Cancellation));
        Assert.DoesNotContain("did not stop", second.Terminal.Screen);
        Assert.Equal(1, Assert.Single(Assert.Single((await second.StatusAsync()).Profiles).Bindings).Budget.RequestsUsed);
    }

    /// <summary>The broker stops only after its caller has closed the connection, or has had the time to read.</summary>
    [Fact]
    public async Task The_last_status_reaches_a_caller_that_reads_it_a_moment_later()
    {
        await using var upstream = await FakeUpstream.StartAsync();
        var first = await UnlockAsync(origin: upstream.Origin);
        Assert.Equal(200, (await first.ForwardAsync()).Status);
        var isLate = true;
        var channel = new TestChannel(Address, Lock, async (connection, buffer) =>
        {
            if (isLate)
            {
                isLate = false;
                await Task.Delay(LateRead, Cancellation);
            }

            return await connection.ReadAsync(buffer, Cancellation);
        });

        var (outcome, status) = await RunningBroker.TakeOverAsync(channel, Patience);

        Assert.Equal(StopOutcome.Stopped, outcome);
        Assert.NotNull(status);
        Assert.Equal(1, Assert.Single(Assert.Single(status.Profiles).Bindings).Budget.RequestsUsed);
        Assert.Equal(ExitCodes.Success, await first.Run.WaitAsync(Patience, Cancellation));
    }

    /// <summary>Whoever reads that the keys are wiped has to be able to rely on it.</summary>
    [Fact]
    public async Task A_lost_answer_does_not_show_that_a_broker_has_stopped()
    {
        using var goesOn = _world.Occupy(_ => Answer("204 No Content"));
        var isLost = false;
        var lose = LoseAnswer();
        var channel = new TestChannel(Address, Lock, async (connection, buffer) =>
        {
            var count = await lose(connection, buffer);
            isLost = true;
            return count;
        });

        // The same outcome follows when the time is up before there is an answer, so there has to be plenty of it.
        Assert.Equal(StopOutcome.GoesOn, await RunningBroker.StopAsync(channel, Patience));

        Assert.True(isLost);
        Assert.Contains(Lock, goesOn.ReceivedText);
    }

    /// <summary>It still has its keys, and ends only when it notices that nobody can reach it.</summary>
    [Fact]
    public async Task A_broker_that_has_lost_its_socket_is_not_said_to_have_stopped()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "A pipe stays with the program that created it, so it cannot get lost");
        var broker = await UnlockAsync();
        File.Delete(_world.Address);

        Assert.Equal(StopOutcome.Unconfirmed, await RunningBroker.StopAsync(Address, Patience));

        Assert.False(broker.Run.IsCompleted);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_broker_that_refuses_or_does_not_answer_goes_on_and_is_not_waited_for(bool refuses)
    {
        using var service = _world.Occupy(
            _ => refuses ? Answer("403 Forbidden", $"{BrokerProtocol.ErrorHeader}: {BrokerErrorCodes.LockNotAllowed}") : null);

        // One that does not answer is given all of the time, in which a slow machine has to get the request there.
        var outcome = await RunningBroker.StopAsync(Address, refuses ? Patience : TimeSpan.FromSeconds(3));

        Assert.Equal(StopOutcome.GoesOn, outcome);
        await service.StopAsync();
        Assert.Contains(Lock, service.ReceivedText);
        Assert.Equal(1, service.Connections);
    }

    [Fact]
    public async Task A_broker_that_ends_while_it_is_asked_for_its_status_is_no_other_program()
    {
        var broker = await UnlockAsync();
        var answers = 0;
        var channel = new TestChannel(Address, Status, async (connection, buffer) =>
        {
            await HearAsync(connection, buffer);
            if (++answers > AttemptsOfOneCall)
            {
                broker.Daemon.RequestStop("test");
                await broker.Run.WaitAsync(Patience, Cancellation);
            }

            return 0;
        });

        Assert.Equal(ListenerKind.None, (await RunningBroker.FindAsync(channel, Patience)).Kind);
    }

    [Fact]
    public async Task The_next_broker_is_found_after_one_that_ended_without_an_answer()
    {
        await UnlockAsync();
        var answers = 0;
        var channel = new TestChannel(Address, Status, async (connection, buffer) =>
        {
            var count = await HearAsync(connection, buffer);
            return ++answers > AttemptsOfOneCall ? count : 0;
        });

        Assert.Equal(ListenerKind.Broker, (await RunningBroker.FindAsync(channel, Patience)).Kind);
    }

    private Task<RunningTestBroker> UnlockAsync(IBrokerChannel? channel = null, string origin = "http://127.0.0.1:9") =>
        _world.UnlockAsync(
            _world.Vault(_world.ProfileFor(origin)),
            adjust: environment => environment with { OpenChannel = _ => channel ?? Address });

    private static string Answer(string status, params string[] headers) =>
        RecordingListener.Response(status, "", [$"{BrokerProtocol.VersionHeader}: {BrokerProtocol.Version}", .. headers]);

    /// <summary>Returns once the broker has answered or closed the connection.</summary>
    private static ValueTask<int> HearAsync(Stream connection, Memory<byte> buffer) =>
        connection.ReadAtLeastAsync(buffer, minimumBytes: 1, throwOnEndOfStream: false, Cancellation);

    /// <param name="breaks">Whether reading fails instead of finding the end. Both happen when the other side is gone.</param>
    private static Func<Stream, Memory<byte>, ValueTask<int>> LoseAnswer(bool breaks = false) => async (connection, buffer) =>
    {
        await HearAsync(connection, buffer);
        return breaks ? throw new IOException("The connection is broken") : 0;
    };

    /// <summary>The address of a broker, which by default cannot be taken away from it, as on Windows.</summary>
    /// <param name="request">How the request starts whose answer is read by <paramref name="read"/>.</param>
    private sealed class TestChannel(
        IBrokerChannel address, string request, Func<Stream, Memory<byte>, ValueTask<int>> read) : IBrokerChannel
    {
        public bool CanReplaceListener { get; init; }

        public async ValueTask<Stream?> ConnectAsync(CancellationToken cancellationToken) =>
            await address.ConnectAsync(cancellationToken) is { } connection
                ? new TestConnection(connection, Encoding.ASCII.GetBytes(request), read)
                : null;

        public ValueTask<IDisposable?> ReserveAsync(CancellationToken cancellationToken) => address.ReserveAsync(cancellationToken);

        public IBrokerListener Listen() => address.Listen();
    }

    private sealed class TestConnection(
        Stream connection, byte[] request, Func<Stream, Memory<byte>, ValueTask<int>> read) : Stream
    {
        private bool _isMeant;

        public override bool CanRead => true;

        public override bool CanWrite => true;

        public override bool CanSeek => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            _isMeant |= buffer.Span.StartsWith(request);
            await connection.WriteAsync(buffer, cancellationToken);
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            _isMeant ? read(connection, buffer) : connection.ReadAsync(buffer, cancellationToken);

        public override Task FlushAsync(CancellationToken cancellationToken) => connection.FlushAsync(cancellationToken);

        public override void Flush() => connection.Flush();

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                connection.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
