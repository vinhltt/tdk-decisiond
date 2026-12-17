namespace Tdkd.Vault.Age;

/// <summary>The Bech32 text form that age gives to keys. It works on bytes, because the text of an identity is a secret.</summary>
/// <remarks>The checksum is the one of BIP 173. Like age, this does not enforce the length limit of that document.</remarks>
internal static class Bech32
{
    private const int ChecksumLength = 6;
    private const int BitsPerSymbol = 5;

    private static ReadOnlySpan<byte> Symbols => "qpzry9x8gf2tvdw0s3jn54khce6mua7l"u8;

    public static int EncodedLength(int prefixLength, int dataLength) =>
        prefixLength + 1 + (dataLength * 8 + BitsPerSymbol - 1) / BitsPerSymbol + ChecksumLength;

    /// <param name="prefix">Letters and hyphens. Its case decides the case of the whole text.</param>
    /// <param name="text">Receives exactly <see cref="EncodedLength"/> bytes.</param>
    public static void Encode(ReadOnlySpan<byte> prefix, ReadOnlySpan<byte> data, Span<byte> text)
    {
        var isUpper = IsUpper(prefix);
        prefix.CopyTo(text);
        text[prefix.Length] = (byte)'1';
        var position = prefix.Length + 1;
        var checksum = ChecksumOfPrefix(prefix);

        int pending = 0, pendingBits = 0;
        foreach (var value in data)
        {
            pending = ((pending << 8) | value) & 0xfff;
            pendingBits += 8;
            while (pendingBits >= BitsPerSymbol)
            {
                pendingBits -= BitsPerSymbol;
                Append((pending >> pendingBits) & 31, text);
            }
        }

        if (pendingBits > 0)
        {
            Append((pending << (BitsPerSymbol - pendingBits)) & 31, text);
        }

        var final = checksum;
        for (var i = 0; i < ChecksumLength; i++)
        {
            final = Advance(final, 0);
        }

        final ^= 1;
        for (var i = ChecksumLength - 1; i >= 0; i--)
        {
            text[position++] = Symbol((int)(final >> (BitsPerSymbol * i)) & 31);
        }

        void Append(int symbol, Span<byte> target)
        {
            checksum = Advance(checksum, symbol);
            target[position++] = Symbol(symbol);
        }

        byte Symbol(int symbol) => isUpper ? ToUpper(Symbols[symbol]) : Symbols[symbol];
    }

    /// <summary>Reads a text that must have exactly this prefix, in the same case, and exactly this much data.</summary>
    /// <returns>False when anything is wrong; <paramref name="data"/> is then zeroed.</returns>
    public static bool TryDecode(ReadOnlySpan<byte> prefix, ReadOnlySpan<byte> text, Span<byte> data)
    {
        var isValid = text.Length == EncodedLength(prefix.Length, data.Length)
            && text.StartsWith(prefix)
            && text[prefix.Length] == (byte)'1'
            && TryDecodeSymbols(text[(prefix.Length + 1)..], ChecksumOfPrefix(prefix), IsUpper(prefix), data);
        if (!isValid)
        {
            data.Clear();
        }

        return isValid;
    }

    private static bool TryDecodeSymbols(ReadOnlySpan<byte> symbols, uint checksum, bool isUpper, Span<byte> data)
    {
        int pending = 0, pendingBits = 0, written = 0;
        for (var i = 0; i < symbols.Length; i++)
        {
            var character = symbols[i];
            if (isUpper ? character is >= (byte)'a' and <= (byte)'z' : character is >= (byte)'A' and <= (byte)'Z')
            {
                return false;
            }

            var symbol = Symbols.IndexOf(ToLower(character));
            if (symbol < 0)
            {
                return false;
            }

            checksum = Advance(checksum, symbol);
            if (i >= symbols.Length - ChecksumLength)
            {
                continue;
            }

            pending = ((pending << BitsPerSymbol) | symbol) & 0xfff;
            pendingBits += BitsPerSymbol;
            if (pendingBits >= 8)
            {
                pendingBits -= 8;
                data[written++] = (byte)(pending >> pendingBits);
            }
        }

        // The bits that fill up the last symbol must be zero, otherwise two texts would stand for the same key.
        return checksum == 1 && (pending & ((1 << pendingBits) - 1)) == 0;
    }

    private static uint ChecksumOfPrefix(ReadOnlySpan<byte> prefix)
    {
        var checksum = 1u;
        foreach (var character in prefix)
        {
            checksum = Advance(checksum, ToLower(character) >> 5);
        }

        checksum = Advance(checksum, 0);
        foreach (var character in prefix)
        {
            checksum = Advance(checksum, ToLower(character) & 31);
        }

        return checksum;
    }

    private static uint Advance(uint checksum, int symbol)
    {
        var top = checksum >> 25;
        checksum = ((checksum & 0x1ffffff) << 5) ^ (uint)symbol;
        checksum ^= (top & 1) != 0 ? 0x3b6a57b2u : 0;
        checksum ^= (top & 2) != 0 ? 0x26508e6du : 0;
        checksum ^= (top & 4) != 0 ? 0x1ea119fau : 0;
        checksum ^= (top & 8) != 0 ? 0x3d4233ddu : 0;
        checksum ^= (top & 16) != 0 ? 0x2a1462b3u : 0;
        return checksum;
    }

    private static bool IsUpper(ReadOnlySpan<byte> prefix) => prefix[0] is >= (byte)'A' and <= (byte)'Z';

    private static byte ToUpper(byte character) =>
        character is >= (byte)'a' and <= (byte)'z' ? (byte)(character - 32) : character;

    private static byte ToLower(byte character) =>
        character is >= (byte)'A' and <= (byte)'Z' ? (byte)(character + 32) : character;
}
