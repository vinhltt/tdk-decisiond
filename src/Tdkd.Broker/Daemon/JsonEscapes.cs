using System.Buffers;
using System.Globalization;

namespace Tdkd.Broker.Daemon;

internal delegate bool BytesTest(ReadOnlySpan<byte> bytes);

/// <summary>
/// Resolves the escapes that JSON allows inside a text, in any bytes. It does not ask whether they are JSON: what a parser
/// refuses, such as a cut off answer or two values in a row, shows its text to a reader all the same.
/// </summary>
internal static class JsonEscapes
{
    /// <summary>
    /// How often the escapes of one answer are resolved. Each time resolves one level of JSON inside a JSON text, and halves a
    /// row of backslashes, so 23 times are enough for an answer of the largest size that has nothing but backslashes in it.
    /// </summary>
    public const int MaxPasses = 32;

    private const byte Backslash = (byte)'\\';

    /// <summary>Stands for every character that is not ASCII. It is in no key, and in no text that is valid UTF-8.</summary>
    private const byte NotAscii = 0xFF;

    /// <summary>
    /// Runs <paramref name="test"/> on what the bytes say after their escapes were resolved once, twice and so on, until
    /// nothing is left to resolve. Returns true when the test does for any of these, and also when escapes are left after
    /// <see cref="MaxPasses"/>, because then nobody knows what the bytes say.
    /// </summary>
    /// <param name="pool">Lends the one buffer for this, which is cleared before it goes back.</param>
    public static bool AnyReading(ReadOnlySpan<byte> text, ArrayPool<byte> pool, BytesTest test)
    {
        if (!text.Contains(Backslash))
        {
            return false;
        }

        var buffer = pool.Rent(text.Length);
        try
        {
            text.CopyTo(buffer);
            var length = text.Length;
            for (var pass = 0; ; pass++)
            {
                var resolved = Resolve(buffer.AsSpan(0, length));

                // An escape is always longer than what it stands for.
                if (resolved == length)
                {
                    return false;
                }

                if (pass == MaxPasses || test(buffer.AsSpan(0, resolved)))
                {
                    return true;
                }

                length = resolved;
            }
        }
        finally
        {
            pool.Return(buffer, clearArray: true);
        }
    }

    /// <summary>Resolves every escape once, in place, and returns the new length.</summary>
    private static int Resolve(Span<byte> text)
    {
        var read = 0;
        var written = 0;
        while (true)
        {
            var next = text[read..].IndexOf(Backslash);
            var plain = next < 0 ? text.Length - read : next;
            text.Slice(read, plain).CopyTo(text[written..]);
            read += plain;
            written += plain;
            if (next < 0)
            {
                return written;
            }

            (text[written], var length) = ReadEscape(text[read..]);
            written++;
            read += length;
        }
    }

    /// <summary>
    /// Reads the escape at the start of <paramref name="text"/>. A backslash that starts none stands for itself, so that one
    /// malformed escape does not hide what comes after it.
    /// </summary>
    private static (byte Character, int Length) ReadEscape(ReadOnlySpan<byte> text) => text.Length < 2
        ? (Backslash, 1)
        : text[1] switch
        {
            (byte)'"' or (byte)'/' or Backslash => (text[1], 2),
            (byte)'b' => ((byte)'\b', 2),
            (byte)'f' => ((byte)'\f', 2),
            (byte)'n' => ((byte)'\n', 2),
            (byte)'r' => ((byte)'\r', 2),
            (byte)'t' => ((byte)'\t', 2),
            (byte)'u' when text.Length >= 6 && ushort.TryParse(
                text.Slice(2, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var code) =>
                (code < 0x80 ? (byte)code : NotAscii, 6),
            _ => (Backslash, 1),
        };
}
