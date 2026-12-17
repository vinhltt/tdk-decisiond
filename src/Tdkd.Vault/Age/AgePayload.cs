using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Tdkd.Vault.Age;

/// <summary>The binary part of an age file: a nonce, then the content in chunks that are encrypted one by one.</summary>
internal static class AgePayload
{
    private const int ChunkLength = 64 * 1024;
    private const int TagLength = 16;
    private const int NonceLength = 16;
    private const int KeyLength = 32;

    public static int EncryptedLength(int contentLength) =>
        checked(NonceLength + contentLength + Math.Max(1, (contentLength + ChunkLength - 1) / ChunkLength) * TagLength);

    /// <param name="output">Receives exactly <see cref="EncryptedLength"/> bytes.</param>
    public static void Encrypt(ReadOnlySpan<byte> fileKey, ReadOnlySpan<byte> content, Span<byte> output)
    {
        var nonce = output[..NonceLength];
        RandomNumberGenerator.Fill(nonce);
        output = output[NonceLength..];

        using var cipher = CreateCipher(fileKey, nonce);
        Span<byte> chunkNonce = stackalloc byte[12];
        for (long index = 0; ; index++)
        {
            var length = Math.Min(ChunkLength, content.Length);
            var isLast = length == content.Length;
            SetChunkNonce(chunkNonce, index, isLast);
            cipher.Encrypt(chunkNonce, content[..length], output[..length], output.Slice(length, TagLength));
            if (isLast)
            {
                return;
            }

            content = content[length..];
            output = output[(length + TagLength)..];
        }
    }

    /// <summary>Returns the content in a new buffer that the caller owns and zeroes. Damaged content is never returned in part.</summary>
    /// <exception cref="AgeException"><see cref="AgeError.InvalidPayload"/>, or <see cref="AgeError.InvalidHeader"/> for a missing nonce.</exception>
    public static byte[] Decrypt(ReadOnlySpan<byte> fileKey, ReadOnlySpan<byte> payload)
    {
        if (payload.Length < NonceLength)
        {
            throw AgeHeader.Invalid("The age file ends before its content");
        }

        // Only a file without any content may end with an empty chunk.
        var chunks = payload[NonceLength..];
        var (fullChunks, rest) = Math.DivRem(chunks.Length, ChunkLength + TagLength);
        if (rest < TagLength ? rest != 0 || fullChunks == 0 : rest == TagLength && fullChunks > 0)
        {
            throw Invalid();
        }

        var content = SecretBytes.Allocate(chunks.Length - (fullChunks + (rest > 0 ? 1 : 0)) * TagLength);
        var isComplete = false;
        try
        {
            using var cipher = CreateCipher(fileKey, payload[..NonceLength]);
            DecryptChunks(cipher, chunks, content);
            isComplete = true;
            return content;
        }
        catch (AuthenticationTagMismatchException)
        {
            throw Invalid();
        }
        finally
        {
            if (!isComplete)
            {
                SecretBytes.Zero(content);
            }
        }
    }

    private static void DecryptChunks(ChaCha20Poly1305 cipher, ReadOnlySpan<byte> chunks, Span<byte> content)
    {
        Span<byte> chunkNonce = stackalloc byte[12];
        for (long index = 0; ; index++)
        {
            var isLast = chunks.Length <= ChunkLength + TagLength;
            var length = isLast ? chunks.Length - TagLength : ChunkLength;
            SetChunkNonce(chunkNonce, index, isLast);
            cipher.Decrypt(chunkNonce, chunks[..length], chunks.Slice(length, TagLength), content[..length]);
            if (isLast)
            {
                return;
            }

            chunks = chunks[(length + TagLength)..];
            content = content[length..];
        }
    }

    /// <summary>The nonce is an 11-byte big-endian chunk number and a flag that marks the last chunk.</summary>
    private static void SetChunkNonce(Span<byte> nonce, long index, bool isLast)
    {
        nonce.Clear();
        BinaryPrimitives.WriteInt64BigEndian(nonce[3..], index);
        nonce[11] = isLast ? (byte)1 : (byte)0;
    }

    private static ChaCha20Poly1305 CreateCipher(ReadOnlySpan<byte> fileKey, ReadOnlySpan<byte> nonce)
    {
        Span<byte> key = stackalloc byte[KeyLength];
        try
        {
            HKDF.DeriveKey(HashAlgorithmName.SHA256, fileKey, key, nonce, "payload"u8);
            return new ChaCha20Poly1305(key);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    private static AgeException Invalid() => new(AgeError.InvalidPayload, "The content of the age file is damaged");
}
