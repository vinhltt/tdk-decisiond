using System.Buffers;

namespace Tdkd.Vault.Payload;

/// <summary>A growing output buffer for text that contains secrets. Every buffer it gives up is zeroed first.</summary>
internal sealed class SecretBufferWriter : IBufferWriter<byte>, IDisposable
{
    private const int InitialLength = 4096;

    private byte[] _buffer = SecretBytes.Allocate(InitialLength);
    private int _written;

    public ReadOnlySpan<byte> Written => _buffer.AsSpan(0, _written);

    public void Advance(int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, _buffer.Length - _written);
        _written += count;
    }

    public Memory<byte> GetMemory(int sizeHint = 0)
    {
        var needed = Math.Max(sizeHint, 1);
        if (_buffer.Length - _written < needed)
        {
            var larger = SecretBytes.Allocate(checked(Math.Max(2 * _buffer.Length, _written + needed)));
            Written.CopyTo(larger);
            SecretBytes.Zero(_buffer);
            _buffer = larger;
        }

        return _buffer.AsMemory(_written);
    }

    public Span<byte> GetSpan(int sizeHint = 0) => GetMemory(sizeHint).Span;

    public void Dispose() => SecretBytes.Zero(_buffer);
}
