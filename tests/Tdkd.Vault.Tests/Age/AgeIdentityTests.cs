using System.Text;
using Tdkd.Vault.Age;

namespace Tdkd.Vault.Tests.Age;

public class AgeIdentityTests
{
    // The example pair of the age specification.
    private const string Text = "AGE-SECRET-KEY-1GFPYYSJZGFPYYSJZGFPYYSJZGFPYYSJZGFPYYSJZGFPYYSJZGFPQ4EGAEX";
    private const string RecipientText = "age1zvkyg2lqzraa2lnjvqej32nkuu0ues2s82hzrye869xeexvn73equnujwj";

    [Fact]
    public void The_example_of_the_specification_is_read_and_written()
    {
        using var identity = Parse(Text);

        Assert.Equal(Text, Encoding.ASCII.GetString(identity.ToText()));
        Assert.Equal(RecipientText, RecipientTextOf(identity));
    }

    [Fact]
    public void A_new_identity_survives_the_text_form()
    {
        using var identity = AgeIdentity.Generate();
        using var copy = Parse(Encoding.ASCII.GetString(identity.ToText()) + "\r\n");

        Assert.Equal(identity.Recipient(), copy.Recipient());
    }

    [Theory]
    [InlineData("")]
    [InlineData("AGE-SECRET-KEY-1")]
    [InlineData("age1zvkyg2lqzraa2lnjvqej32nkuu0ues2s82hzrye869xeexvn73equnujwj")]
    [InlineData("age-secret-key-1gfpyysjzgfpyysjzgfpyysjzgfpyysjzgfpyysjzgfpyysjzgfpq4egaex")]
    [InlineData("AGE-SECRET-KEY-1GFPYYSJZGFPYYSJZGFPYYSJZGFPYYSJZGFPYYSJZGFPYYSJZGFPQ4EGAEXX")]
    [InlineData("AGE-SECRET-KEY-1GFPYYSJZGFPYYSJZGFPYYSJZGFPYYSJZGFPYYSJZGFPYYSJZGFPQ4EGAE")]
    [InlineData("AGE-SECRET-KEY-1gFPYYSJZGFPYYSJZGFPYYSJZGFPYYSJZGFPYYSJZGFPYYSJZGFPQ4EGAEX")]
    [InlineData("AGE-SECRET-KEY-1BFPYYSJZGFPYYSJZGFPYYSJZGFPYYSJZGFPYYSJZGFPYYSJZGFPQ4EGAEX")]
    public void Text_that_is_not_an_identity_is_refused(string text)
    {
        Assert.False(AgeIdentity.TryParse(Encoding.ASCII.GetBytes(text), out _));
    }

    [Fact]
    public void One_wrong_character_anywhere_is_noticed()
    {
        for (var position = 0; position < Text.Length; position++)
        {
            var changed = Encoding.ASCII.GetBytes(Text);
            changed[position] = changed[position] == (byte)'Q' ? (byte)'P' : (byte)'Q';

            Assert.False(AgeIdentity.TryParse(changed, out _));
        }
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    [InlineData(8, false)]
    public void Bits_that_belong_to_no_key_are_refused(int unusedBits, bool isValid)
    {
        // 32 bytes fill 51 symbols and one bit of the next one, which has four unused bits.
        const string symbols = "qpzry9x8gf2tvdw0s3jn54khce6mua7l";
        int[] data = [.. Enumerable.Repeat(0, 51), unusedBits];
        var checksum = Checksum("age-secret-key-", data);

        var text = "AGE-SECRET-KEY-1"
            + string.Concat(data.Concat(checksum).Select(symbol => char.ToUpperInvariant(symbols[symbol])));

        Assert.Equal(isValid, AgeIdentity.TryParse(Encoding.ASCII.GetBytes(text), out _));
    }

    [Fact]
    public void Disposing_wipes_the_secret()
    {
        var identity = AgeIdentity.Generate();
        var before = identity.ToText();

        identity.Dispose();

        Assert.NotEqual(before, identity.ToText());
        Assert.Equal(Encoding.ASCII.GetBytes("AGE-SECRET-KEY-1QQQQQQQ"), identity.ToText()[..23]);
    }

    /// <summary>The public text form. Only tests build it; the product has no code for it.</summary>
    internal static string RecipientTextOf(AgeIdentity identity)
    {
        var text = new byte[Bech32.EncodedLength("age".Length, AgeIdentity.KeyLength)];
        Bech32.Encode("age"u8, identity.Recipient(), text);
        return Encoding.ASCII.GetString(text);
    }

    /// <summary>The checksum as BIP 173 writes it down, so that texts the product never makes can be tried too.</summary>
    private static int[] Checksum(string prefix, int[] data)
    {
        uint[] generator = [0x3b6a57b2, 0x26508e6d, 0x1ea119fa, 0x3d4233dd, 0x2a1462b3];
        var checksum = 1u;
        foreach (var value in prefix.Select(c => c >> 5).Append(0).Concat(prefix.Select(c => c & 31)).Concat(data).Concat(new int[6]))
        {
            var top = checksum >> 25;
            checksum = ((checksum & 0x1ffffff) << 5) ^ (uint)value;
            for (var i = 0; i < 5; i++)
            {
                checksum ^= ((top >> i) & 1) != 0 ? generator[i] : 0;
            }
        }

        return [.. Enumerable.Range(0, 6).Select(i => (int)((checksum ^ 1) >> (5 * (5 - i))) & 31)];
    }

    private static AgeIdentity Parse(string text)
    {
        Assert.True(AgeIdentity.TryParse(Encoding.ASCII.GetBytes(text), out var identity));
        return identity;
    }
}
