using System.Security.Cryptography;
using Tdkd.Broker.Daemon;

namespace Tdkd.Broker.Tests.Daemon;

public class BodyReaderTests
{
    private const int Limit = 1_000_000;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(300_000)]
    [InlineData(Limit)]
    public async Task A_body_up_to_the_limit_is_read_completely(int length)
    {
        var body = RandomNumberGenerator.GetBytes(length);

        Assert.Equal(body, await BodyReader.ReadAsync(new SlowStream(body), Limit, new RecordingPool(), Token));
    }

    [Fact]
    public async Task A_larger_body_is_refused()
    {
        Assert.Null(await BodyReader.ReadAsync(new SlowStream(new byte[Limit + 1]), Limit, new RecordingPool(), Token));
    }

    /// <summary>An answer can repeat the key, and the memory of the buffers goes to whoever asks for a buffer next.</summary>
    [Theory]
    [InlineData(300_000, false)]
    [InlineData(Limit + 1, false)]
    [InlineData(300_000, true)]
    public async Task Nothing_of_a_body_stays_in_the_buffers_it_went_through(int length, bool isCut)
    {
        var pool = new RecordingPool();
        var stream = new SlowStream(Enumerable.Repeat((byte)'s', length).ToArray(), isCut);

        var reading = BodyReader.ReadAsync(stream, Limit, pool, Token);
        if (isCut)
        {
            await Assert.ThrowsAsync<IOException>(() => reading);
        }
        else
        {
            await reading;
        }

        // Together they are as large as the body, so no other buffer held it.
        Assert.InRange(pool.Rented.Sum(array => array.Length), Math.Min(length, Limit), int.MaxValue);
        pool.RequireCleared();
    }

    /// <summary>Gives a part of the content at a time, as a network does, and can fail at the end.</summary>
    private sealed class SlowStream(byte[] content, bool isCut = false) : MemoryStream(content)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var count = await base.ReadAsync(buffer[..Math.Min(buffer.Length, 10_007)], cancellationToken);
            return count == 0 && isCut ? throw new IOException("sample") : count;
        }
    }
}
