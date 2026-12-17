using System.Security.Cryptography;

namespace Tdkd.Vault.Age;

/// <summary>
/// Writes and reads files in the age format, version 1 of the C2SP specification, limited to X25519 and passphrases. There
/// is no ASCII armor, no plugin and no SSH key.
/// </summary>
internal static class AgeFile
{
    /// <summary>Encrypts to every given recipient; each of their identities alone can open the file.</summary>
    public static byte[] Encrypt(ReadOnlySpan<byte> content, IReadOnlyList<byte[]> recipients)
    {
        ArgumentOutOfRangeException.ThrowIfZero(recipients.Count);
        Span<byte> fileKey = stackalloc byte[FileKeyWrap.FileKeyLength];
        try
        {
            RandomNumberGenerator.Fill(fileKey);
            var stanzas = new List<AgeStanza>(recipients.Count);
            foreach (var recipient in recipients)
            {
                stanzas.Add(X25519Stanza.Wrap(fileKey, recipient));
            }

            return Assemble(stanzas, fileKey, content);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(fileKey);
        }
    }

    /// <param name="workFactor">Base-two logarithm of the scrypt cost; 18 needs 256 MiB of memory.</param>
    public static byte[] EncryptWithPassphrase(ReadOnlySpan<byte> content, ReadOnlySpan<byte> passphrase, int workFactor)
    {
        Span<byte> fileKey = stackalloc byte[FileKeyWrap.FileKeyLength];
        try
        {
            RandomNumberGenerator.Fill(fileKey);
            return Assemble([ScryptStanza.Wrap(fileKey, passphrase, workFactor)], fileKey, content);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(fileKey);
        }
    }

    /// <summary>Returns the content in a new buffer that the caller owns and zeroes.</summary>
    /// <exception cref="AgeException">The file is damaged, or it is not encrypted to this identity.</exception>
    public static byte[] Decrypt(ReadOnlySpan<byte> file, AgeIdentity identity)
    {
        var header = ParseHeader(file);
        Span<byte> fileKey = stackalloc byte[FileKeyWrap.FileKeyLength];
        Span<byte> candidate = stackalloc byte[FileKeyWrap.FileKeyLength];
        try
        {
            // Every X25519 entry is checked, so a malformed one is an error wherever it stands.
            var isOpen = false;
            foreach (var stanza in header.Stanzas)
            {
                if (stanza.Type == X25519Stanza.Type && X25519Stanza.TryUnwrap(stanza, identity, candidate) && !isOpen)
                {
                    candidate.CopyTo(fileKey);
                    isOpen = true;
                }
            }

            return isOpen ? Open(file, header, fileKey) : throw NoMatch();
        }
        finally
        {
            CryptographicOperations.ZeroMemory(fileKey);
            CryptographicOperations.ZeroMemory(candidate);
        }
    }

    /// <summary>Returns the content in a new buffer that the caller owns and zeroes.</summary>
    /// <param name="maxWorkFactor">A file that asks for more is refused before it can exhaust the memory.</param>
    /// <exception cref="AgeException">The file is damaged, or the passphrase is wrong.</exception>
    public static byte[] DecryptWithPassphrase(ReadOnlySpan<byte> file, ReadOnlySpan<byte> passphrase, int maxWorkFactor)
    {
        var header = ParseHeader(file);
        Span<byte> fileKey = stackalloc byte[FileKeyWrap.FileKeyLength];
        try
        {
            return header.Stanzas[0].Type == ScryptStanza.Type
                && ScryptStanza.TryUnwrap(header.Stanzas[0], passphrase, maxWorkFactor, fileKey)
                    ? Open(file, header, fileKey)
                    : throw NoMatch();
        }
        finally
        {
            CryptographicOperations.ZeroMemory(fileKey);
        }
    }

    private static AgeHeader ParseHeader(ReadOnlySpan<byte> file)
    {
        var header = AgeHeader.Parse(file);

        // A passphrase tells the reader who wrote the file. Other entries next to it would break that expectation.
        return header.Stanzas.Count > 1 && header.Stanzas.Any(stanza => stanza.Type == ScryptStanza.Type)
            ? throw AgeHeader.Invalid("The age header mixes a passphrase with other entries")
            : header;
    }

    private static byte[] Open(ReadOnlySpan<byte> file, AgeHeader header, ReadOnlySpan<byte> fileKey)
    {
        header.Verify(file, fileKey);
        return AgePayload.Decrypt(fileKey, file[header.Length..]);
    }

    private static byte[] Assemble(IReadOnlyList<AgeStanza> stanzas, ReadOnlySpan<byte> fileKey, ReadOnlySpan<byte> content)
    {
        var header = AgeHeader.Write(stanzas, fileKey);
        var file = new byte[header.Length + AgePayload.EncryptedLength(content.Length)];
        header.CopyTo(file, 0);
        AgePayload.Encrypt(fileKey, content, file.AsSpan(header.Length));
        return file;
    }

    private static AgeException NoMatch() => new(AgeError.NoMatch, "The secret does not open the age file");
}
