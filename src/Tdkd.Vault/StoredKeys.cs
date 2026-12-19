using System.Security.Cryptography;
using System.Text;
using Tdkd.Vault.Payload;

namespace Tdkd.Vault;

/// <summary>Creates and compares the keys that the vault itself stores.</summary>
public static class StoredKeys
{
    private const int HintSuffixLength = 4;

    /// <summary>
    /// With a shorter secret part nothing is shown. Four characters would be too much of it, and what looks like a public
    /// prefix can be most of a key that a person made up.
    /// </summary>
    private const int MinimumSecretLength = 16;

    private const int MaxPrefixParts = 3;
    private const int MaxPrefixPartLength = 8;

    /// <summary>Copies a key that the user typed. The caller still owns and zeroes its own buffer.</summary>
    /// <exception cref="ArgumentException">
    /// The key is empty or has a character that cannot be part of an HTTP header. The message does not quote the key.
    /// </exception>
    public static StoredKey Create(ReadOnlySpan<byte> key)
    {
        RequirePrintable(key);
        return new StoredKey(SecretBytes.Copy(key), HintFor(key));
    }

    /// <summary>Tells whether a typed key is the stored one. The time it takes does not depend on where they differ.</summary>
    public static bool Matches(this StoredKey stored, ReadOnlySpan<byte> key) =>
        CryptographicOperations.FixedTimeEquals(stored.Value.Span, key);

    /// <summary>
    /// Returns the public prefix and the last four characters, such as <c>sk-sample-…a1b2</c>, to find the key in the
    /// dashboard of its provider. A short key has only <c>…</c>.
    /// </summary>
    internal static string HintFor(ReadOnlySpan<byte> key)
    {
        var prefix = key[..PublicPrefixLength(key)];
        var secret = key[prefix.Length..];
        return secret.Length < MinimumSecretLength
            ? "…"
            : $"{Encoding.ASCII.GetString(prefix)}…{Encoding.ASCII.GetString(secret[^HintSuffixLength..])}";
    }

    internal static void RequirePrintable(ReadOnlySpan<byte> key)
    {
        if (key.IsEmpty || key.ContainsAnyExceptInRange((byte)' ', (byte)'~'))
        {
            throw new ArgumentException("A key must consist of printable ASCII characters", nameof(key));
        }
    }

    /// <summary>
    /// Providers start their keys with short lower-case words, such as <c>sk-or-v1-</c>. Digits count only in a version, or
    /// the first groups of a key in the form of a UUID would be shown as well.
    /// </summary>
    private static int PublicPrefixLength(ReadOnlySpan<byte> key)
    {
        var length = 0;
        for (var part = 0; part < MaxPrefixParts; part++)
        {
            var partLength = key[length..].IndexOfAny((byte)'-', (byte)'_');
            if (partLength is <= 0 or > MaxPrefixPartLength || !IsPublicWord(key.Slice(length, partLength)))
            {
                break;
            }

            length += partLength + 1;
        }

        return length;
    }

    private static bool IsPublicWord(ReadOnlySpan<byte> part) =>
        !part.ContainsAnyExceptInRange((byte)'a', (byte)'z')
        || (part[0] == (byte)'v' && !part[1..].ContainsAnyExceptInRange((byte)'0', (byte)'9'));
}
