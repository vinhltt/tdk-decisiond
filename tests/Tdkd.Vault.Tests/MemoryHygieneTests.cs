using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Tdkd.Vault.Age;
using Tdkd.Vault.Payload;

namespace Tdkd.Vault.Tests;

/// <summary>
/// Searches the memory of this process for secrets after everything that held them was disposed. A library that copies a
/// secret into a buffer of its own is found this way; reading the code would not show it.
/// </summary>
[Collection(nameof(MemoryHygieneTests))]
[CollectionDefinition(nameof(MemoryHygieneTests), DisableParallelization = true)]
public class MemoryHygieneTests
{
    public MemoryHygieneTests() => Assert.SkipUnless(OperatingSystem.IsLinux(), "Needs /proc/self/mem");

    [Fact]
    public void A_key_derivation_leaves_no_copy_of_the_passphrase_or_the_key()
    {
        using var collector = new StoppedCollector();
        var passphrase = RandomText(40);
        var key = SecretBytes.Allocate(32);
        Scrypt.DeriveKey(passphrase, "sample salt"u8, costExponent: 10, blockSize: 8, parallelism: 1, key);

        AssertGoneAfterWiping(("passphrase", passphrase), ("derived key", key));
    }

    [Fact]
    public void A_closed_vault_leaves_no_copy_of_its_secrets()
    {
        using var collector = new StoppedCollector();
        using var sandbox = new VaultSandbox();
        byte[] passphrase = RandomText(40), newPassphrase = RandomText(40), apiKey = RandomText(201);
        apiKey[100] = (byte)'"'; // JSON escapes this character, which takes a different way through the libraries.
        byte[] recoveryKey;
        using (var vault = sandbox.Store.Create(passphrase, withRecovery: true))
        {
            recoveryKey = SecretBytes.Copy(vault.RecoveryKey!);
            AddKey(vault.Session, apiKey);
            vault.Session.ChangePassphrase(newPassphrase);
        }

        using (var session = sandbox.Store.Open(newPassphrase))
        {
            Assert.True(((StoredKey)session.Payload.Profiles[0].Bindings[0].Key!).Matches(apiKey));
        }

        sandbox.Store.OpenWithRecovery(recoveryKey).Dispose();
        var identity = AgeFile.DecryptWithPassphrase(
            File.ReadAllBytes(sandbox.Files.IdentityFile), newPassphrase, VaultSandbox.LowWorkFactor);

        AssertGoneAfterWiping(
            ("passphrase", passphrase),
            ("new passphrase", newPassphrase),
            ("start of the key", apiKey.AsMemory(0, 100)),
            ("end of the key", apiKey.AsMemory(101)),
            ("main identity", identity),
            ("recovery key", recoveryKey));
    }

    /// <summary>These copies exist for a while, so this test is about the collection at the end and lets it happen.</summary>
    [Fact]
    public void Closing_a_vault_removes_the_copies_that_the_curve_library_made()
    {
        using var sandbox = new VaultSandbox();
        var recoveryKey = sandbox.CreateVault();
        sandbox.Store.OpenWithRecovery(recoveryKey).Dispose();
        byte[] identity;
        using (sandbox.Store.Open(VaultSandbox.Passphrase))
        {
            identity = AgeFile.DecryptWithPassphrase(
                File.ReadAllBytes(sandbox.Files.IdentityFile), VaultSandbox.Passphrase, VaultSandbox.LowWorkFactor);
        }

        // The curve sets a few bits of the first and the last byte, so only the bytes between them are the same in a copy.
        AssertGoneAfterWiping(
            ("raw main identity", Decode(identity).AsMemory(1, AgeIdentity.KeyLength - 2)),
            ("raw recovery key", Decode(recoveryKey).AsMemory(1, AgeIdentity.KeyLength - 2)));
    }

    [Fact]
    public void The_search_finds_copies_that_nobody_wiped()
    {
        using var collector = new StoppedCollector();
        var secret = RandomText(40);
        var patterns = new[] { new InvertedSecret(secret) };
        Assert.Equal([1], ProcessMemory.CountCopies(patterns));

        var copy = secret.ToArray();
        var text = Encoding.ASCII.GetString(secret);
        SecretBytes.Zero(secret);

        Assert.Equal([2], ProcessMemory.CountCopies(patterns));
        GC.KeepAlive(copy);
        GC.KeepAlive(text);
    }

    private static void AddKey(IVaultSession session, ReadOnlySpan<byte> apiKey)
    {
        var profile = new VaultProfile { Name = "sample-dev" };
        profile.Bindings.Add(new VaultBinding { Name = "openrouter", Key = StoredKeys.Create(apiKey) });
        session.Payload.Profiles.Add(profile);
        session.Save(session.Payload);
    }

    private static byte[] Decode(ReadOnlySpan<byte> identity)
    {
        var secret = SecretBytes.Allocate(AgeIdentity.KeyLength);
        Assert.True(Bech32.TryDecode("AGE-SECRET-KEY-"u8, identity, secret));
        return secret;
    }

    private static void AssertGoneAfterWiping(params (string Name, Memory<byte> Secret)[] secrets)
    {
        var patterns = secrets.Select(item => new InvertedSecret(item.Secret.Span)).ToArray();
        Assert.All(ProcessMemory.CountCopies(patterns), count => Assert.True(count > 0, "The search does not find a live secret"));

        foreach (var (_, secret) in secrets)
        {
            CryptographicOperations.ZeroMemory(secret.Span);
        }

        var remaining = ProcessMemory.CountCopies(patterns).Zip(secrets, (count, item) => $"{item.Name}: {count}");
        Assert.Equal(secrets.Select(item => $"{item.Name}: 0"), remaining);
    }

    /// <summary>Only letters, because a copy with escaped characters in it would not be recognized.</summary>
    private static byte[] RandomText(int length)
    {
        var text = SecretBytes.Allocate(length);
        for (var i = 0; i < length; i++)
        {
            text[i] = (byte)RandomNumberGenerator.GetInt32('A', 'Z' + 1);
        }

        return text;
    }

    /// <summary>
    /// Keeps the garbage collector from removing forgotten copies by chance, which would hide them from the test. Other tests
    /// would use up the memory set aside for this, so nothing else runs at the same time.
    /// </summary>
    private sealed class StoppedCollector : IDisposable
    {
        private const long Budget = 50_000_000;

        public StoppedCollector() => Assert.True(GC.TryStartNoGCRegion(Budget));

        /// <summary>Throws when a collection happened after all, because the result of the test is then worthless.</summary>
        public void Dispose() => GC.EndNoGCRegion();
    }

    /// <summary>A secret as bytes and as UTF-16 text, inverted so that the search does not find its own pattern.</summary>
    private sealed class InvertedSecret
    {
        public InvertedSecret(ReadOnlySpan<byte> secret)
        {
            Bytes = new byte[secret.Length];
            Text = new byte[2 * secret.Length];
            for (var i = 0; i < secret.Length; i++)
            {
                Bytes[i] = (byte)~secret[i];
                Text[2 * i] = (byte)~secret[i];
                Text[2 * i + 1] = 0xff;
            }
        }

        public byte[] Bytes { get; }

        public byte[] Text { get; }
    }

    private static class ProcessMemory
    {
        private const int BlockLength = 1 << 20;

        /// <summary>The search leaves out the buffer it reads into, but nothing else.</summary>
        private static readonly byte[] Buffer = SecretBytes.Allocate(BlockLength);

        public static int[] CountCopies(InvertedSecret[] secrets)
        {
            var counts = new int[secrets.Length];
            var step = BlockLength - secrets.Max(secret => secret.Text.Length);
            using var memory = File.OpenHandle("/proc/self/mem", FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            foreach (var (start, end) in Regions())
            {
                for (var position = start; position < end; position += step)
                {
                    // Blocks overlap, so a copy across a boundary is found; one inside the overlap is counted once only.
                    var block = ReadInverted(memory, position, (int)Math.Min(BlockLength, end - position));
                    var limit = position + step >= end ? block.Length : step;
                    for (var i = 0; i < secrets.Length; i++)
                    {
                        counts[i] += CountIn(block, secrets[i].Bytes, limit) + CountIn(block, secrets[i].Text, limit);
                    }
                }
            }

            SecretBytes.Zero(Buffer);
            return counts;
        }

        private static int CountIn(ReadOnlySpan<byte> block, ReadOnlySpan<byte> pattern, int limit)
        {
            var count = 0;
            for (var position = 0; ; position++)
            {
                var found = block[position..].IndexOf(pattern);
                position += found;
                if (found < 0 || position >= limit)
                {
                    return count;
                }

                count++;
            }
        }

        private static Span<byte> ReadInverted(SafeFileHandle memory, long position, int length)
        {
            int read;
            try
            {
                read = RandomAccess.Read(memory, Buffer.AsSpan(0, length), position);
            }
            catch (IOException)
            {
                return []; // The region was released after the list was read.
            }

            foreach (ref var word in MemoryMarshal.Cast<byte, ulong>(Buffer.AsSpan()))
            {
                word = ~word;
            }

            return Buffer.AsSpan(0, read);
        }

        private static List<(long Start, long End)> Regions()
        {
            var bufferStart = Marshal.UnsafeAddrOfPinnedArrayElement(Buffer, 0).ToInt64();
            var bufferEnd = bufferStart + Buffer.Length;
            var regions = new List<(long, long)>();
            foreach (var line in File.ReadAllLines("/proc/self/maps"))
            {
                var fields = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                var isKernelPage = fields.Length > 5 && fields[5].StartsWith("[v", StringComparison.Ordinal);
                if (fields[1][0] != 'r' || isKernelPage)
                {
                    continue;
                }

                var range = fields[0].Split('-').Select(address => Convert.ToInt64(address, 16)).ToArray();
                if (range[0] < bufferEnd && bufferStart < range[1])
                {
                    regions.Add((range[0], bufferStart));
                    regions.Add((bufferEnd, range[1]));
                }
                else
                {
                    regions.Add((range[0], range[1]));
                }
            }

            return regions;
        }
    }
}
