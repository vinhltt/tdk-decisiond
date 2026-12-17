using System.Security.Cryptography;

namespace Tdkd.Vault;

/// <summary>Helpers for the <c>byte[]</c> buffers that hold secrets. Secrets are never kept as text objects.</summary>
public static class SecretBytes
{
    /// <summary>
    /// Allocates a zeroed buffer the garbage collector never moves, so compaction leaves no stray copy behind.
    /// </summary>
    public static byte[] Allocate(int length) => GC.AllocateArray<byte>(length, pinned: true);

    /// <summary>Copies a secret into a buffer that the caller owns and zeroes.</summary>
    public static byte[] Copy(ReadOnlySpan<byte> secret)
    {
        var copy = Allocate(secret.Length);
        secret.CopyTo(copy);
        return copy;
    }

    public static void Zero(byte[]? secret) => CryptographicOperations.ZeroMemory(secret);
}
