namespace Tdkd.Client.Tests;

public class SafeTextTests
{
    [Theory]
    [InlineData(0x1B)] // escape
    [InlineData(0x0A)] // line feed
    [InlineData(0x85)] // next line
    [InlineData(0x200B)] // zero width space
    [InlineData(0x202E)] // right-to-left override
    [InlineData(0x2028)] // line separator
    [InlineData(0x034F)] // combining grapheme joiner
    [InlineData(0x3164)] // Hangul filler
    [InlineData(0x2800)] // empty Braille pattern
    [InlineData(0xFE0F)] // variation selector
    [InlineData(0xE0100)] // variation selector supplement
    [InlineData(0xE0002)] // unassigned, between the tags
    [InlineData(0xE0041)] // tag
    [InlineData(0xE000)] // private use
    public void A_character_that_shows_nothing_becomes_a_space(int character) =>
        Assert.Equal("a b", SafeText.OneLine($"a{char.ConvertFromUtf32(character)}b"));

    [Theory]
    [InlineData("Mẫu này không dùng được")]
    [InlineData("サンプル, 샘플, образец")]
    [InlineData("{\"error\": \"sample\"} \U0001F600")]
    public void Text_in_any_language_stays_as_it_is(string text) => Assert.Equal(text, SafeText.OneLine(text));

    [Fact]
    public void Text_that_is_cut_says_so() => Assert.Equal("aaa...", SafeText.OneLine("aaaa", 3));
}
