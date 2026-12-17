using System.Text;

namespace Tdkd.Vault.Passphrases;

/// <summary>Estimates how hard a passphrase is to guess, to refuse weak ones before they protect a vault.</summary>
/// <remarks>
/// An agent can copy the vault and guess offline, so the estimate is meant to be low rather than high: letters count as
/// words of a language even when they are random, and repeated or consecutive characters count for nothing. It cannot
/// recognize a quotation or a personal fact, so a program that asks for a passphrase should offer
/// <see cref="PassphraseGenerator"/> first.
/// </remarks>
public static class PassphraseStrength
{
    /// <summary>Refuses five random words (65 bits) and accepts six (77 bits).</summary>
    public const int MinimumBits = 70;

    private const double LetterBits = 4.7; // log2(26)
    private const double DigitBits = 3.3; // log2(10)
    private const double SymbolBits = 5; // log2(32)
    private const double SeparatorBits = 2; // one of the few characters that people put between words

    private const double WordBits = 13; // one of the 8,000 most common words
    private const int WordLength = 9;
    private const double FurtherLetterBits = 2; // words without a space between them, or a long word

    private const int RepeatLength = 3;

    private enum CharacterKind
    {
        Letter,
        Digit,
        Symbol,
    }

    public static bool IsSufficient(ReadOnlySpan<byte> passphrase) => EstimateBits(passphrase) >= MinimumBits;

    /// <param name="passphrase">UTF-8 text.</param>
    public static double EstimateBits(ReadOnlySpan<byte> passphrase)
    {
        var bits = 0.0;
        var start = 0;
        while (start < passphrase.Length)
        {
            var end = start + 1;
            while (end < passphrase.Length && BelongTogether(passphrase[end - 1], passphrase[end]))
            {
                end++;
            }

            bits += EstimatePart(passphrase, start, end);
            start = end;
        }

        return bits;
    }

    /// <summary>Splits into words, numbers and single symbols. A capital letter after a small one starts a new word.</summary>
    private static bool BelongTogether(byte previous, byte next)
    {
        var kind = KindOf(next);
        return kind != CharacterKind.Symbol
            && kind == KindOf(previous)
            && !(char.IsAsciiLetterUpper((char)next) && !char.IsAsciiLetterUpper((char)previous));
    }

    private static double EstimatePart(ReadOnlySpan<byte> passphrase, int start, int end)
    {
        var count = 0;
        for (var index = start; index < end; index++)
        {
            count += IsPredictable(passphrase, index) ? 0 : 1;
        }

        switch (KindOf(passphrase[start]))
        {
            case CharacterKind.Letter:
                return Math.Min(count * LetterBits, WordBits) + Math.Max(0, count - WordLength) * FurtherLetterBits;
            case CharacterKind.Digit:
                return count * DigitBits;
            default:
                var symbol = passphrase[start];
                return passphrase[..start].Contains(symbol) ? 0
                    : " -_.,"u8.Contains(symbol) ? SeparatorBits
                    : SymbolBits;
        }
    }

    /// <summary>
    /// True for a character that goes on with a sequence such as <c>abc</c>, <c>321</c> or <c>aaa</c>, that ends three
    /// characters seen before, or that is not the first byte of a character.
    /// </summary>
    private static bool IsPredictable(ReadOnlySpan<byte> passphrase, int index)
    {
        if ((passphrase[index] & 0xc0) == 0x80)
        {
            return true;
        }

        if (index < RepeatLength - 1)
        {
            return false;
        }

        var step = passphrase[index] - passphrase[index - 1];
        if (step is >= -1 and <= 1 && step == passphrase[index - 1] - passphrase[index - 2])
        {
            return true;
        }

        var recent = passphrase.Slice(index - RepeatLength + 1, RepeatLength);
        for (var earlier = 0; earlier <= index - RepeatLength; earlier++)
        {
            if (Ascii.EqualsIgnoreCase(passphrase.Slice(earlier, RepeatLength), recent))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>A byte of a character outside ASCII counts as a letter.</summary>
    private static CharacterKind KindOf(byte character) =>
        char.IsAsciiLetter((char)character) || character >= 0x80 ? CharacterKind.Letter
        : char.IsAsciiDigit((char)character) ? CharacterKind.Digit
        : CharacterKind.Symbol;
}
