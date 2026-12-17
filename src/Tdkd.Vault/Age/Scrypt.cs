using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Security.Cryptography;

namespace Tdkd.Vault.Age;

/// <summary>The scrypt key derivation of RFC 7914.</summary>
/// <remarks>
/// BouncyCastle has scrypt too, but it leaves copies of the passphrase and of the derived key on the managed heap, where
/// nobody can wipe them. Here PBKDF2 comes from the runtime and every buffer in between is wiped before it is released.
/// </remarks>
internal static unsafe class Scrypt
{
    private const int WordsPerChunk = 16; // one Salsa20 block
    private const int VectorsPerChunk = 4;
    private const int ChunkLength = WordsPerChunk * sizeof(uint);

    /// <param name="costExponent">Base-two logarithm of the cost parameter N.</param>
    /// <param name="blockSize">The parameter r. One derivation needs 128 * r * N bytes of memory.</param>
    /// <param name="parallelism">The parameter p. The lanes run one after the other.</param>
    /// <param name="key">Receives the derived key; its length decides how many bytes are derived.</param>
    /// <exception cref="OutOfMemoryException">The memory for the cost parameter is not available.</exception>
    public static void DeriveKey(
        ReadOnlySpan<byte> passphrase,
        ReadOnlySpan<byte> salt,
        int costExponent,
        int blockSize,
        int parallelism,
        Span<byte> key)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(costExponent);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(costExponent, 30);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(blockSize);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(parallelism);

        var blockLength = checked(2 * ChunkLength * blockSize);
        var lanes = SecretBytes.Allocate(checked(blockLength * parallelism));

        // The table of N blocks and two working blocks. The memory is unmanaged so that it goes back to the system at once;
        // the garbage collector would keep the 256 MiB of an unlock for a long time.
        var tableBlocks = (nuint)1 << costExponent;
        var memoryLength = checked((tableBlocks + 2) * (nuint)blockLength);
        var memory = (Vector128<uint>*)NativeMemory.AlignedAlloc(memoryLength, ChunkLength);
        try
        {
            Rfc2898DeriveBytes.Pbkdf2(passphrase, salt, lanes, 1, HashAlgorithmName.SHA256);
            for (var lane = 0; lane < parallelism; lane++)
            {
                MixLane(lanes.AsSpan(lane * blockLength, blockLength), memory, tableBlocks);
            }

            Rfc2898DeriveBytes.Pbkdf2(passphrase, lanes, key, 1, HashAlgorithmName.SHA256);
        }
        finally
        {
            NativeMemory.Clear(memory, memoryLength);
            NativeMemory.AlignedFree(memory);
            SecretBytes.Zero(lanes);
        }
    }

    /// <summary>scryptROMix: fills the table with successive blocks, then reads it in an order the data decides.</summary>
    private static void MixLane(Span<byte> lane, Vector128<uint>* table, nuint tableBlocks)
    {
        var vectors = (nuint)(lane.Length / sizeof(Vector128<uint>));
        var current = table + tableBlocks * vectors;
        var next = current + vectors;

        Load(lane, table);
        for (nuint index = 1; index < tableBlocks; index++)
        {
            MixBlock(table + (index - 1) * vectors, table + index * vectors, vectors);
        }

        MixBlock(table + (tableBlocks - 1) * vectors, current, vectors);
        for (nuint round = 0; round < tableBlocks; round++)
        {
            // The specification reads 64 bits here, but the low 32 are enough for every cost this method accepts.
            var index = current[vectors - VectorsPerChunk].ToScalar() & (tableBlocks - 1);
            MixBlock(current, table + index * vectors, next, vectors);
            var previous = current;
            current = next;
            next = previous;
        }

        Store(current, lane);
    }

    /// <summary>scryptBlockMix: the chunks with an even index go to the first half of the output, the others to the second.</summary>
    private static void MixBlock(Vector128<uint>* input, Vector128<uint>* output, nuint vectors)
    {
        var last = input + vectors - VectorsPerChunk;
        var (a, b, c, d) = (last[0], last[1], last[2], last[3]);
        var odd = output + vectors / 2;
        for (nuint chunk = 0; chunk < vectors; chunk += 2 * VectorsPerChunk)
        {
            Salsa(ref a, ref b, ref c, ref d, input[chunk], input[chunk + 1], input[chunk + 2], input[chunk + 3]);
            (output[0], output[1], output[2], output[3]) = (a, b, c, d);
            output += VectorsPerChunk;

            Salsa(ref a, ref b, ref c, ref d, input[chunk + 4], input[chunk + 5], input[chunk + 6], input[chunk + 7]);
            (odd[0], odd[1], odd[2], odd[3]) = (a, b, c, d);
            odd += VectorsPerChunk;
        }
    }

    /// <summary>The same for the exclusive-or of two blocks, without writing that block to memory first.</summary>
    private static void MixBlock(Vector128<uint>* input, Vector128<uint>* other, Vector128<uint>* output, nuint vectors)
    {
        var last = vectors - VectorsPerChunk;
        var a = input[last] ^ other[last];
        var b = input[last + 1] ^ other[last + 1];
        var c = input[last + 2] ^ other[last + 2];
        var d = input[last + 3] ^ other[last + 3];
        var odd = output + vectors / 2;
        for (nuint chunk = 0; chunk < vectors; chunk += 2 * VectorsPerChunk)
        {
            Salsa(
                ref a, ref b, ref c, ref d,
                input[chunk] ^ other[chunk],
                input[chunk + 1] ^ other[chunk + 1],
                input[chunk + 2] ^ other[chunk + 2],
                input[chunk + 3] ^ other[chunk + 3]);
            (output[0], output[1], output[2], output[3]) = (a, b, c, d);
            output += VectorsPerChunk;

            Salsa(
                ref a, ref b, ref c, ref d,
                input[chunk + 4] ^ other[chunk + 4],
                input[chunk + 5] ^ other[chunk + 5],
                input[chunk + 6] ^ other[chunk + 6],
                input[chunk + 7] ^ other[chunk + 7]);
            (odd[0], odd[1], odd[2], odd[3]) = (a, b, c, d);
            odd += VectorsPerChunk;
        }
    }

    /// <summary>Adds a chunk to the state with exclusive-or, then applies the Salsa20/8 core.</summary>
    /// <remarks>
    /// The words are kept in diagonal order, see <see cref="DiagonalWord"/>, so each step of the core works on whole vectors.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Salsa(
        ref Vector128<uint> a, ref Vector128<uint> b, ref Vector128<uint> c, ref Vector128<uint> d,
        Vector128<uint> chunk0, Vector128<uint> chunk1, Vector128<uint> chunk2, Vector128<uint> chunk3)
    {
        var startA = a ^ chunk0;
        var startB = b ^ chunk1;
        var startC = c ^ chunk2;
        var startD = d ^ chunk3;
        var (x0, x1, x2, x3) = (startA, startB, startC, startD);
        for (var doubleRound = 0; doubleRound < 4; doubleRound++)
        {
            // Columns.
            x1 ^= RotateLeft(x0 + x3, 7);
            x2 ^= RotateLeft(x1 + x0, 9);
            x3 ^= RotateLeft(x2 + x1, 13);
            x0 ^= RotateLeft(x3 + x2, 18);

            x1 = Vector128.Shuffle(x1, Vector128.Create(3u, 0, 1, 2));
            x2 = Vector128.Shuffle(x2, Vector128.Create(2u, 3, 0, 1));
            x3 = Vector128.Shuffle(x3, Vector128.Create(1u, 2, 3, 0));

            // Rows.
            x3 ^= RotateLeft(x0 + x1, 7);
            x2 ^= RotateLeft(x3 + x0, 9);
            x1 ^= RotateLeft(x2 + x3, 13);
            x0 ^= RotateLeft(x1 + x2, 18);

            x1 = Vector128.Shuffle(x1, Vector128.Create(1u, 2, 3, 0));
            x2 = Vector128.Shuffle(x2, Vector128.Create(2u, 3, 0, 1));
            x3 = Vector128.Shuffle(x3, Vector128.Create(3u, 0, 1, 2));
        }

        a = startA + x0;
        b = startB + x1;
        c = startC + x2;
        d = startD + x3;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<uint> RotateLeft(Vector128<uint> value, int count) => (value << count) | (value >>> (32 - count));

    private static void Load(ReadOnlySpan<byte> lane, Vector128<uint>* block)
    {
        var words = (uint*)block;
        for (var word = 0; word < lane.Length / sizeof(uint); word++)
        {
            words[word] = BinaryPrimitives.ReadUInt32LittleEndian(lane[(DiagonalWord(word) * sizeof(uint))..]);
        }
    }

    private static void Store(Vector128<uint>* block, Span<byte> lane)
    {
        var words = (uint*)block;
        for (var word = 0; word < lane.Length / sizeof(uint); word++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(lane[(DiagonalWord(word) * sizeof(uint))..], words[word]);
        }
    }

    /// <summary>Position in the specified layout of the word that the diagonal layout keeps at <paramref name="word"/>.</summary>
    private static int DiagonalWord(int word) =>
        word / WordsPerChunk * WordsPerChunk + word % WordsPerChunk * 5 % WordsPerChunk;
}
