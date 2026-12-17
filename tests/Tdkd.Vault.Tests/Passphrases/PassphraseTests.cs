using System.Security.Cryptography;
using System.Text;
using Tdkd.Vault.Passphrases;

namespace Tdkd.Vault.Tests.Passphrases;

public class PassphraseTests
{
    [Fact]
    public void The_embedded_list_is_the_published_one()
    {
        using var stream = Wordlist.OpenResource();

        Assert.Equal(
            "addd35536511597a02fa0a9ff1e5284677b8883b83e986e43f15a3db996b903e", Convert.ToHexStringLower(SHA256.HashData(stream)));
        Assert.Equal(7776, Wordlist.Count);
        Assert.Equal("abacus", Encoding.ASCII.GetString(Wordlist.Word(0)));
        Assert.Equal("zoom", Encoding.ASCII.GetString(Wordlist.Word(7775)));
    }

    [Fact]
    public void Every_generated_passphrase_is_six_words_of_the_list_and_strong_enough()
    {
        var words = AllWords();
        for (var i = 0; i < 2000; i++)
        {
            var passphrase = PassphraseGenerator.Generate();

            Assert.True(PassphraseStrength.IsSufficient(passphrase));
            Assert.True(IsSixWords(Encoding.ASCII.GetString(passphrase), words));
        }
    }

    [Fact]
    public void Generated_passphrases_use_the_whole_list()
    {
        // 2000 passphrases hold 12000 random words. All of them from one half of the list would be a chance of 1 in 2^12000.
        var seen = Enumerable.Range(0, 2000)
            .SelectMany(_ => Encoding.ASCII.GetString(PassphraseGenerator.Generate()).Split('-'))
            .ToHashSet();

        Assert.InRange(seen.Count, 5000, 7776);
    }

    [Fact]
    public void Five_random_words_are_never_enough()
    {
        for (var i = 0; i < 2000; i++)
        {
            var words = Enumerable.Range(0, 5)
                .Select(_ => Encoding.ASCII.GetString(Wordlist.Word(RandomNumberGenerator.GetInt32(Wordlist.Count))))
                .Where(word => !word.Contains('-'));

            Assert.False(PassphraseStrength.IsSufficient(Encoding.ASCII.GetBytes(string.Join(' ', words))));
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("password1234")]
    [InlineData("Tr0ub4dor&3")]
    [InlineData("correct horse battery staple")]
    [InlineData("CorrectHorseBatteryStaple")]
    [InlineData("iloveyoubabygirl")]
    [InlineData("supercalifragilisticexpialidocious")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    [InlineData("abcdefghijklmnopqrstuvwxyz0123456789zyxwvutsrqponmlkjihgfedcba")]
    [InlineData("asdasdasdasdasdasdasdasdasdasdasdasdasdasdasdasdasdasdasdasdasd")]
    [InlineData("sample sample sample Sample SAMPLE sample sample sample sample")]
    [InlineData("qwertyuiopasdfghjklzxcvbnm1234567890")]
    [InlineData("1234567890123456789012345678901234567890")]
    [InlineData("--------------------------------------------------------------")]
    [InlineData("mật khẩu của tôi")]
    public void A_weak_passphrase_is_refused(string passphrase)
    {
        Assert.False(PassphraseStrength.IsSufficient(Encoding.UTF8.GetBytes(passphrase)));
    }

    [Theory]
    [InlineData("abacus-zoom-velvet-mocha-drizzle-canteen")]
    [InlineData("Abacus Zoom Velvet Mocha Drizzle Canteen")]
    [InlineData("q7#Vn2!xKd9@Lm4$Tz8%")]
    [InlineData("R7kq2VwZ9mXc4TbN8sHd3LgP")]
    [InlineData("con mèo vàng ngủ trên mái nhà ngói")]
    public void A_strong_passphrase_is_accepted(string passphrase)
    {
        Assert.True(PassphraseStrength.IsSufficient(Encoding.UTF8.GetBytes(passphrase)));
    }

    private static HashSet<string> AllWords() =>
        [.. Enumerable.Range(0, Wordlist.Count).Select(index => Encoding.ASCII.GetString(Wordlist.Word(index)))];

    /// <summary>Four words of the list contain a hyphen themselves, so splitting is not enough.</summary>
    private static bool IsSixWords(string passphrase, HashSet<string> words, int count = PassphraseGenerator.WordCount)
    {
        if (count == 1)
        {
            return words.Contains(passphrase);
        }

        for (var end = passphrase.IndexOf('-'); end >= 0; end = passphrase.IndexOf('-', end + 1))
        {
            if (words.Contains(passphrase[..end]) && IsSixWords(passphrase[(end + 1)..], words, count - 1))
            {
                return true;
            }
        }

        return false;
    }
}
