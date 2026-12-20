using System.Buffers;

namespace Tdkd.Broker.Daemon;

/// <summary>Reads bodies completely, up to a limit, and leaves nothing of them in the buffers it used.</summary>
internal static class BodyReader
{
    private const int FirstBuffer = 64 * 1024;

    /// <summary>Returns null when the stream holds more than <paramref name="limit"/> bytes.</summary>
    /// <param name="pool">
    /// Lends the buffers. Every one of them is cleared before it goes back, because an answer can repeat the key.
    /// </param>
    public static async Task<byte[]?> ReadAsync(
        Stream stream, long limit, ArrayPool<byte> pool, CancellationToken cancellationToken)
    {
        var buffer = pool.Rent(FirstBuffer);
        var length = 0;
        try
        {
            while (true)
            {
                if (length == buffer.Length)
                {
                    var larger = pool.Rent(buffer.Length * 2);
                    buffer.CopyTo(larger, 0);
                    pool.Return(buffer, clearArray: true);
                    buffer = larger;
                }

                var count = await stream.ReadAsync(buffer.AsMemory(length), cancellationToken);
                if (count == 0)
                {
                    return buffer.AsSpan(0, length).ToArray();
                }

                length += count;
                if (length > limit)
                {
                    return null;
                }
            }
        }
        finally
        {
            pool.Return(buffer, clearArray: true);
        }
    }
}
