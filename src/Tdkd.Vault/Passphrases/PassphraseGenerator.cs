using System.Security.Cryptography;

namespace Tdkd.Vault.Passphrases;

/// <summary>Makes passphrases that a person can type and nobody can guess.</summary>
public static class PassphraseGenerator
{
    /// <summary>Six words out of 7,776 are 77 bits.</summary>
    public const int WordCount = 6;

    private const byte Separator = (byte)'-';

    /// <summary>
    /// Returns random lower-case words joined by hyphens, in a new buffer that the caller owns and zeroes. The result always
    /// satisfies <see cref="PassphraseStrength.IsSufficient"/>.
    /// </summary>
    public static byte[] Generate()
    {
        while (true)
        {
            // A few combinations, such as one with the same word twice, look weak to the check every passphrase has to pass.
            var candidate = JoinRandomWords();
            if (PassphraseStrength.IsSufficient(candidate))
            {
                return candidate;
            }

            SecretBytes.Zero(candidate);
        }
    }

    private static byte[] JoinRandomWords()
    {
        Span<int> chosen = stackalloc int[WordCount];
        var length = WordCount - 1;
        foreach (ref var index in chosen)
        {
            index = RandomNumberGenerator.GetInt32(Wordlist.Count);
            length += Wordlist.Word(index).Length;
        }

        var passphrase = SecretBytes.Allocate(length);
        var position = 0;
        foreach (var index in chosen)
        {
            if (position > 0)
            {
                passphrase[position++] = Separator;
            }

            var word = Wordlist.Word(index);
            word.CopyTo(passphrase.AsSpan(position));
            position += word.Length;
        }

        chosen.Clear();
        return passphrase;
    }
}
