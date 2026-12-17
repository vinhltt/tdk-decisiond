using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using Curve = Org.BouncyCastle.Math.EC.Rfc7748.X25519;

namespace Tdkd.Vault.Age;

/// <summary>An X25519 identity: the secret that opens files encrypted to its recipient.</summary>
/// <remarks>
/// The recipient is the public half of the key pair, but this product treats it as confidential, because whoever knows it
/// can write a file that the identity opens. It exists only as raw bytes; nothing here turns it into text.
/// </remarks>
internal sealed class AgeIdentity : IDisposable
{
    public const int KeyLength = 32;

    private readonly byte[] _secret;

    private AgeIdentity(byte[] secret) => _secret = secret;

    private static ReadOnlySpan<byte> TextPrefix => "AGE-SECRET-KEY-"u8;

    public static AgeIdentity Generate()
    {
        var secret = SecretBytes.Allocate(KeyLength);
        RandomNumberGenerator.Fill(secret);
        return new AgeIdentity(secret);
    }

    /// <param name="text">The <c>AGE-SECRET-KEY-1…</c> form. Spaces and line ends around it are ignored.</param>
    public static bool TryParse(ReadOnlySpan<byte> text, [NotNullWhen(true)] out AgeIdentity? identity)
    {
        var secret = SecretBytes.Allocate(KeyLength);
        identity = Bech32.TryDecode(TextPrefix, text.Trim(" \t\r\n"u8), secret) ? new AgeIdentity(secret) : null;
        return identity is not null;
    }

    /// <summary>Returns an identity of its own that the caller disposes.</summary>
    public AgeIdentity Copy() => new(SecretBytes.Copy(_secret));

    /// <summary>Returns the <c>AGE-SECRET-KEY-1…</c> form in a new buffer that the caller owns and zeroes.</summary>
    public byte[] ToText()
    {
        var text = SecretBytes.Allocate(Bech32.EncodedLength(TextPrefix.Length, KeyLength));
        Bech32.Encode(TextPrefix, _secret, text);
        return text;
    }

    /// <summary>Computes the recipient. It is confidential; see the remarks of this class.</summary>
    public byte[] Recipient()
    {
        var recipient = SecretBytes.Allocate(KeyLength);
        Curve.ScalarMultBase(_secret, recipient);
        return recipient;
    }

    /// <summary>Computes the secret that this identity shares with the owner of a public key.</summary>
    /// <returns>False when the public key is one of the few that give everybody the same result.</returns>
    public bool TryAgree(ReadOnlySpan<byte> publicKey, Span<byte> sharedSecret) =>
        Curve.CalculateAgreement(_secret, publicKey, sharedSecret);

    public void Dispose() => SecretBytes.Zero(_secret);
}
