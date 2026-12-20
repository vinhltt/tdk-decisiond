using System.Buffers;

namespace Tdkd.Broker.Tests.Daemon;

/// <summary>Hands out new arrays and keeps those it gets back, so that a test can look into them.</summary>
internal sealed class RecordingPool : ArrayPool<byte>
{
    public List<byte[]> Rented { get; } = [];

    public List<byte[]> Returned { get; } = [];

    public override byte[] Rent(int minimumLength)
    {
        // Larger than asked for, as the real pool does, and not empty, as its arrays may be.
        var array = new byte[minimumLength + 16];
        array.AsSpan().Fill((byte)'?');
        Rented.Add(array);
        return array;
    }

    public override void Return(byte[] array, bool clearArray = false)
    {
        if (clearArray)
        {
            array.AsSpan().Clear();
        }

        Returned.Add(array);
    }

    public void RequireCleared()
    {
        Assert.NotEmpty(Rented);
        Assert.Equal(Rented.Count, Returned.Count);
        Assert.All(Returned, array => Assert.False(array.AsSpan().ContainsAnyExcept((byte)0), "A buffer still holds content"));
    }
}
