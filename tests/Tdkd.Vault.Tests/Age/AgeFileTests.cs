using System.Security.Cryptography;
using System.Text;
using Tdkd.Vault.Age;

namespace Tdkd.Vault.Tests.Age;

public class AgeFileTests
{
    private const int Chunk = 64 * 1024;
    private const int LowWorkFactor = 4;

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(Chunk - 1)]
    [InlineData(Chunk)]
    [InlineData(Chunk + 1)]
    [InlineData(3 * Chunk)]
    public void Every_recipient_can_open_the_file(int length)
    {
        using var first = AgeIdentity.Generate();
        using var second = AgeIdentity.Generate();
        using var stranger = AgeIdentity.Generate();
        var content = RandomNumberGenerator.GetBytes(length);

        var file = AgeFile.Encrypt(content, [first.Recipient(), second.Recipient()]);

        Assert.Equal(content, AgeFile.Decrypt(file, first));
        Assert.Equal(content, AgeFile.Decrypt(file, second));
        AssertFails(AgeError.NoMatch, () => AgeFile.Decrypt(file, stranger));
    }

    [Fact]
    public void Only_the_passphrase_opens_a_passphrase_file()
    {
        var content = RandomNumberGenerator.GetBytes(100);
        using var identity = AgeIdentity.Generate();

        var file = AgeFile.EncryptWithPassphrase(content, "sample one"u8, LowWorkFactor);

        Assert.Equal(content, AgeFile.DecryptWithPassphrase(file, "sample one"u8, LowWorkFactor));
        AssertFails(AgeError.NoMatch, () => AgeFile.DecryptWithPassphrase(file, "sample two"u8, LowWorkFactor));
        AssertFails(AgeError.NoMatch, () => AgeFile.Decrypt(file, identity));
    }

    [Fact]
    public void A_passphrase_does_not_open_a_file_for_recipients()
    {
        using var identity = AgeIdentity.Generate();
        var file = AgeFile.Encrypt([1], [identity.Recipient()]);

        AssertFails(AgeError.NoMatch, () => AgeFile.DecryptWithPassphrase(file, "sample"u8, LowWorkFactor));
    }

    [Fact]
    public void A_work_factor_above_the_limit_is_refused_without_reserving_its_memory()
    {
        // 2^30 would need a terabyte, so this test ends only because the limit is checked first.
        var file = Encoding.Latin1.GetString(AgeFile.EncryptWithPassphrase([1], "sample"u8, LowWorkFactor));
        var line = file.Split('\n')[1];
        var hostile = Encoding.Latin1.GetBytes(file.Replace(line, line[..^1] + "30", StringComparison.Ordinal));

        AssertFails(AgeError.InvalidHeader, () => AgeFile.DecryptWithPassphrase(hostile, "sample"u8, maxWorkFactor: 18));
    }

    [Fact]
    public void No_changed_or_shortened_file_opens()
    {
        using var identity = AgeIdentity.Generate();
        var file = AgeFile.Encrypt(RandomNumberGenerator.GetBytes(20), [identity.Recipient()]);

        for (var position = 0; position < file.Length; position++)
        {
            var changed = (byte[])file.Clone();
            changed[position] ^= 1;
            Assert.Throws<AgeException>(() => AgeFile.Decrypt(changed, identity));
            Assert.Throws<AgeException>(() => AgeFile.Decrypt(file.AsSpan(0, position), identity));
        }
    }

    [Fact]
    public void Two_files_with_the_same_content_have_nothing_in_common()
    {
        using var identity = AgeIdentity.Generate();
        var recipient = identity.Recipient();

        var first = AgeFile.Encrypt(new byte[32], [recipient]);
        var second = AgeFile.Encrypt(new byte[32], [recipient]);

        // Entry, checksum and content differ; only the version line and the marks are the same.
        Assert.NotEqual(first[26..100], second[26..100]);
        Assert.NotEqual(first[^64..^32], second[^64..^32]);
        Assert.NotEqual(first[^32..], second[^32..]);
    }

    [Fact]
    public void A_recipient_that_gives_everybody_the_same_key_is_refused()
    {
        Assert.Throws<ArgumentException>(() => AgeFile.Encrypt([1], [new byte[AgeIdentity.KeyLength]]));
    }

    private static void AssertFails(AgeError expected, Func<byte[]> action) =>
        Assert.Equal(expected, Assert.Throws<AgeException>(action).Error);
}
