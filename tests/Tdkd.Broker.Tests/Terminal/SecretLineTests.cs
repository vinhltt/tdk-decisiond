using System.Text;
using Tdkd.Broker.Terminal;

namespace Tdkd.Broker.Tests.Terminal;

public class SecretLineTests
{
    private const int MaxBytes = 16;

    private static readonly LineKeys Keys = new(
        EndOfInput: 0x04, Erase: 0x7F, EraseWord: 0x17, EraseLine: 0x15, Literal: 0x16, Ignored: [0x1A, 0x12]);

    [Theory]
    [InlineData("\n", "")]
    [InlineData("sample\n", "sample")]
    [InlineData("sample\r", "sample")]
    [InlineData(" a\tb \n", " a\tb ")]
    [InlineData("first\nsecond\n", "first")]
    [InlineData("typo\u007f\u007fed\n", "tyed")]
    [InlineData("a\u007f\u007f\u007fb\n", "b")] // erasing more than there is
    [InlineData("pä\u007fé…\u007f\n", "pé")] // characters of two and three bytes go as a whole
    [InlineData("wrong\u0015right\n", "right")]
    [InlineData("one two_2 \u0017three\n", "one three")]
    [InlineData("naïve…\u0017b\n", "b")]
    [InlineData("a\u001ab\u0012c\n", "abc")] // ignored keys
    [InlineData("a\u0016\u0015b\n", "a\u0015b")] // a key taken as it is
    [InlineData("a\u0000b\n", "a\0b")]
    public void The_keys_of_the_terminal_edit_the_line(string typed, string expected)
    {
        Assert.Equal(LineProgress.Finished, Type(typed, out var secret));
        Assert.Equal(expected, secret);
    }

    [Theory]
    [InlineData("\u0004", LineProgress.Cancelled, null)]
    [InlineData("a\u007f\u0004", LineProgress.Cancelled, null)]
    [InlineData("ab\u0004", LineProgress.Open, null)]
    [InlineData("ab\u0004\u0004", LineProgress.Finished, "ab")]
    [InlineData("ab\u0004c\n", LineProgress.Finished, "abc")]
    [InlineData("ab\u0004\u007f\u0015c\u0017d\n", LineProgress.Finished, "abd")] // what was handed over stays
    internal void The_end_of_input_key_works_as_in_every_other_line(string typed, LineProgress expected, string? line)
    {
        Assert.Equal(expected, Type(typed, out var secret));
        Assert.Equal(line, secret);
    }

    [Fact]
    public void A_key_that_is_switched_off_is_a_character()
    {
        var noKeys = new LineKeys(null, null, null, null, null, []);

        Assert.Equal(LineProgress.Finished, Type("\u0004\u007f\u0015\0\n", out var secret, noKeys));
        Assert.Equal("\u0004\u007f\u0015\0", secret);
    }

    [Fact]
    public void A_line_of_the_greatest_length_is_complete()
    {
        var typed = new string('a', MaxBytes);

        Assert.Equal(LineProgress.Finished, Type(typed + "\n", out var secret));
        Assert.Equal(typed, secret);
    }

    [Theory]
    [InlineData(MaxBytes + 1)]
    [InlineData(10 * MaxBytes)]
    public void A_longer_line_is_read_to_its_end_and_then_refused(int length)
    {
        Assert.Throws<SecretTooLongException>(() => Type(new string('a', length) + "\n", out _));
        Assert.Equal(LineProgress.Open, Type(new string('a', length), out _));
    }

    [Fact]
    public void Erasing_a_line_that_is_too_long_starts_over()
    {
        Assert.Equal(LineProgress.Finished, Type(new string('a', 2 * MaxBytes) + "\u0015sample\n", out var secret));
        Assert.Equal("sample", secret);
    }

    /// <summary>Types until the line is no longer open.</summary>
    private static LineProgress Type(string typed, out string? secret, LineKeys? keys = null)
    {
        using var line = new SecretLine(keys ?? Keys, MaxBytes);
        foreach (var value in Encoding.UTF8.GetBytes(typed))
        {
            var progress = line.Type(value);
            if (progress != LineProgress.Open)
            {
                secret = progress == LineProgress.Finished ? Encoding.UTF8.GetString(line.ToSecret()) : null;
                return progress;
            }
        }

        secret = null;
        return LineProgress.Open;
    }
}
