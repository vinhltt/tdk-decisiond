using Tdkd.Broker.Commands;

namespace Tdkd.Broker.Tests.Commands;

public class WrappedTextTests
{
    [Fact]
    public void Lines_break_between_words_and_keep_every_word()
    {
        var sentence = string.Join(' ', Enumerable.Range(1, 60).Select(number => new string('s', number % 12 + 1)));

        var lines = WrappedText.Lines(sentence).ToList();

        Assert.True(lines.Count > 1);
        Assert.All(lines, line => Assert.InRange(line.Length, 1, WrappedText.Width));
        Assert.Equal(sentence, string.Join(' ', lines));
    }

    [Fact]
    public void A_word_longer_than_a_line_stays_whole()
    {
        var path = "/" + new string('s', WrappedText.Width * 2);

        Assert.Equal(["sample", path, "sample"], WrappedText.Lines($"sample {path} sample"));
        Assert.Equal([""], WrappedText.Lines(""));
    }

    [Theory]
    [InlineData("/sample/wörk", "/sample/wörk")]
    [InlineData("a\u001b[2Jb\r\n", "a\\u{1b}[2Jb\\u{d}\\u{a}")]
    [InlineData("a\u202eb\u200b", "a\\u{202e}b\\u{200b}")] // turns the direction of the text, and takes no space
    public void What_could_drive_or_fool_the_terminal_is_written_out(string text, string visible)
    {
        Assert.Equal(visible, VisibleText.Of(text));
    }
}
