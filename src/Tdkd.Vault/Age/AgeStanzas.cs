using System.Globalization;
using System.Security.Cryptography;

namespace Tdkd.Vault.Age;

/// <summary>Wraps a file key for an X25519 recipient.</summary>
internal static class X25519Stanza
{
    public const string Type = "X25519";

    public static AgeStanza Wrap(ReadOnlySpan<byte> fileKey, ReadOnlySpan<byte> recipient)
    {
        using var ephemeral = AgeIdentity.Generate();
        var share = ephemeral.Recipient();
        Span<byte> wrapKey = stackalloc byte[FileKeyWrap.KeyLength];
        try
        {
            if (!TryDeriveWrapKey(ephemeral, recipient, share, recipient, wrapKey))
            {
                throw new ArgumentException("Not a usable X25519 public key", nameof(recipient));
            }

            return new AgeStanza(Type, [AgeHeader.EncodeBase64(share)], FileKeyWrap.Wrap(wrapKey, fileKey));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(wrapKey);
        }
    }

    /// <returns>False when the stanza is for another identity.</returns>
    /// <exception cref="AgeException"><see cref="AgeError.InvalidHeader"/>.</exception>
    public static bool TryUnwrap(AgeStanza stanza, AgeIdentity identity, Span<byte> fileKey)
    {
        var share = stanza.Arguments.Length == 1 ? AgeHeader.DecodeBase64(stanza.Arguments[0]) : [];
        if (share.Length != AgeIdentity.KeyLength || stanza.Body.Length != FileKeyWrap.WrappedLength)
        {
            throw AgeHeader.Invalid("The age header has a malformed X25519 entry");
        }

        var recipient = identity.Recipient();
        Span<byte> wrapKey = stackalloc byte[FileKeyWrap.KeyLength];
        try
        {
            return TryDeriveWrapKey(identity, share, share, recipient, wrapKey)
                ? FileKeyWrap.TryUnwrap(wrapKey, stanza.Body, fileKey)
                : throw AgeHeader.Invalid("The age header has an unusable X25519 key");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(wrapKey);
            SecretBytes.Zero(recipient);
        }
    }

    private static bool TryDeriveWrapKey(
        AgeIdentity own, ReadOnlySpan<byte> other, ReadOnlySpan<byte> share, ReadOnlySpan<byte> recipient, Span<byte> wrapKey)
    {
        Span<byte> sharedSecret = stackalloc byte[AgeIdentity.KeyLength];
        Span<byte> salt = stackalloc byte[2 * AgeIdentity.KeyLength];
        try
        {
            if (!own.TryAgree(other, sharedSecret))
            {
                return false;
            }

            share.CopyTo(salt);
            recipient.CopyTo(salt[AgeIdentity.KeyLength..]);
            HKDF.DeriveKey(HashAlgorithmName.SHA256, sharedSecret, wrapKey, salt, "age-encryption.org/v1/X25519"u8);
            return true;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(sharedSecret);
            CryptographicOperations.ZeroMemory(salt);
        }
    }
}

/// <summary>Wraps a file key with a passphrase.</summary>
internal static class ScryptStanza
{
    public const string Type = "scrypt";

    private const int SaltLength = 16;
    private const int BlockSize = 8;
    private const int Parallelism = 1;

    public static AgeStanza Wrap(ReadOnlySpan<byte> fileKey, ReadOnlySpan<byte> passphrase, int workFactor)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltLength);
        Span<byte> wrapKey = stackalloc byte[FileKeyWrap.KeyLength];
        try
        {
            DeriveWrapKey(passphrase, salt, workFactor, wrapKey);
            var factor = workFactor.ToString(CultureInfo.InvariantCulture);
            return new AgeStanza(Type, [AgeHeader.EncodeBase64(salt), factor], FileKeyWrap.Wrap(wrapKey, fileKey));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(wrapKey);
        }
    }

    /// <param name="maxWorkFactor">Checked before any memory is reserved, because each step doubles the need.</param>
    /// <returns>False when the passphrase is wrong.</returns>
    /// <exception cref="AgeException"><see cref="AgeError.InvalidHeader"/>.</exception>
    public static bool TryUnwrap(AgeStanza stanza, ReadOnlySpan<byte> passphrase, int maxWorkFactor, Span<byte> fileKey)
    {
        var salt = stanza.Arguments.Length == 2 ? AgeHeader.DecodeBase64(stanza.Arguments[0]) : [];
        if (salt.Length != SaltLength
            || stanza.Body.Length != FileKeyWrap.WrappedLength
            || !TryParseWorkFactor(stanza.Arguments[1], out var workFactor))
        {
            throw AgeHeader.Invalid("The age header has a malformed scrypt entry");
        }

        if (workFactor > maxWorkFactor)
        {
            throw AgeHeader.Invalid("The age file asks for more memory than this program grants");
        }

        Span<byte> wrapKey = stackalloc byte[FileKeyWrap.KeyLength];
        try
        {
            DeriveWrapKey(passphrase, salt, workFactor, wrapKey);
            return FileKeyWrap.TryUnwrap(wrapKey, stanza.Body, fileKey);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(wrapKey);
        }
    }

    /// <summary>Accepts only digits without a leading zero, so that a factor has one spelling.</summary>
    private static bool TryParseWorkFactor(string text, out int workFactor) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out workFactor) && text[0] != '0';

    private static void DeriveWrapKey(ReadOnlySpan<byte> passphrase, ReadOnlySpan<byte> salt, int workFactor, Span<byte> wrapKey)
    {
        ReadOnlySpan<byte> label = "age-encryption.org/v1/scrypt"u8;
        Span<byte> labeledSalt = stackalloc byte[label.Length + SaltLength];
        label.CopyTo(labeledSalt);
        salt.CopyTo(labeledSalt[label.Length..]);
        Scrypt.DeriveKey(passphrase, labeledSalt, workFactor, BlockSize, Parallelism, wrapKey);
    }
}

/// <summary>Encrypts the file key with a key that is used for nothing else, which is why the nonce can be fixed.</summary>
internal static class FileKeyWrap
{
    public const int KeyLength = 32;
    public const int FileKeyLength = 16;
    public const int WrappedLength = FileKeyLength + TagLength;

    private const int TagLength = 16;

    private static ReadOnlySpan<byte> Nonce => new byte[12];

    public static byte[] Wrap(ReadOnlySpan<byte> key, ReadOnlySpan<byte> fileKey)
    {
        var wrapped = new byte[WrappedLength];
        using var cipher = new ChaCha20Poly1305(key);
        cipher.Encrypt(Nonce, fileKey, wrapped.AsSpan(0, FileKeyLength), wrapped.AsSpan(FileKeyLength));
        return wrapped;
    }

    public static bool TryUnwrap(ReadOnlySpan<byte> key, ReadOnlySpan<byte> wrapped, Span<byte> fileKey)
    {
        using var cipher = new ChaCha20Poly1305(key);
        try
        {
            cipher.Decrypt(Nonce, wrapped[..FileKeyLength], wrapped[FileKeyLength..], fileKey);
            return true;
        }
        catch (AuthenticationTagMismatchException)
        {
            return false;
        }
    }
}
