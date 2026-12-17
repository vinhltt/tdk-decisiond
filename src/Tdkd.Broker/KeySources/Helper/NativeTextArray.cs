using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Tdkd.Broker.KeySources.Helper;

/// <summary>
/// Texts in the form that starting a program takes its arguments and its environment in: an array of pointers to
/// zero-terminated texts that ends with a null pointer. All of it is overwritten when the array is disposed, because a
/// variable may hold a secret.
/// </summary>
internal sealed unsafe class NativeTextArray : IDisposable
{
    private readonly int _size;
    private byte* _block;

    /// <exception cref="HelperException">A text contains a zero byte, so the program would see only a part of it.</exception>
    public NativeTextArray(IReadOnlyList<byte[]> texts)
    {
        if (texts.Any(text => text.Contains((byte)0)))
        {
            throw new HelperException("has an argument that no program can be given");
        }

        var textStart = (texts.Count + 1) * sizeof(byte*);
        _size = textStart + texts.Sum(text => text.Length + 1);
        _block = (byte*)NativeMemory.AllocZeroed((nuint)_size);

        var next = _block + textStart;
        for (var index = 0; index < texts.Count; index++)
        {
            Pointers[index] = next;
            texts[index].CopyTo(new Span<byte>(next, texts[index].Length));
            next += texts[index].Length + 1;
        }
    }

    public byte** Pointers => (byte**)_block;

    public void Dispose()
    {
        if (_block is null)
        {
            return;
        }

        CryptographicOperations.ZeroMemory(new Span<byte>(_block, _size));
        NativeMemory.Free(_block);
        _block = null;
    }
}
