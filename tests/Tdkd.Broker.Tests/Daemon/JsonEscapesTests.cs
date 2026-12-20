using System.Buffers;
using System.Text;
using Tdkd.Broker.Daemon;

namespace Tdkd.Broker.Tests.Daemon;

public class JsonEscapesTests
{
    private const string Key = "sk-Sample+key/0123";

    [Theory]
    [InlineData(@"\u0073k-Sample+key/0123")]
    [InlineData(@"sk-Sample+key\/0123")]
    [InlineData(@"sk-Sample\u002bkey\u002F0123")]
    [InlineData(@"sk-Sample\u002Bkey\u002f0123")]
    [InlineData(@"\u0073\u006B\u002d\u0053\u0061\u006D\u0070\u006c\u0065\u002b\u006b\u0065\u0079\u002F\u0030\u0031\u0032\u0033")]
    [InlineData(@"\\u0073k-Sample+key/0123")]
    [InlineData(@"\\\\u0073k-Sample+key\\\\/0123")]
    [InlineData(@"\u005cu0073k-Sample+key/0123")]
    [InlineData(@"\u005c\u0075\u0030\u0030\u0037\u0033k-Sample+key/0123")]
    [InlineData(@"\\\u0073k-Sample+key/0123")]
    [InlineData(@"\ud83d\ude00\u0073k-Sample+key/0123\ud83d\ude00")]
    [InlineData(@"\ude00\ud83d\u0073k-Sample+key/0123")]
    [InlineData(@"\x \u00 \uzzzz \u+073 \u0073k-Sample+key/0123 \")]
    [InlineData("\u00e4\\u00e4\\u0073k-Sample+key/0123")]
    public void The_key_is_found_in_every_spelling(string text)
    {
        Assert.True(Finds(Key, text));
        Assert.True(Finds(Key, $$"""{"error":"bad key {{text}}"}"""));
        Assert.True(Finds(Key, $"data: sample {text}\n\n"));
    }

    /// <summary>A key may have a backslash itself, and then it is only there before that one is resolved as well.</summary>
    [Theory]
    [InlineData(@"sk-sample\nkey-0123", @"sk-sample\\nkey-0123")]
    [InlineData(@"sk-sample\nkey-0123", @"sk-sample\\\\nkey-0123")]
    [InlineData(@"sk-sample\nkey-0123", @"\u0073k-sample\u005cnkey-0123")]
    [InlineData(@"nk-sample-key-0123", @"\\nk-sample-key\u002d0123")]
    public void A_key_is_found_at_every_level_of_escapes(string key, string text) => Assert.True(Finds(key, text));

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(10)]
    public void The_key_is_found_in_JSON_inside_JSON(int levels)
    {
        var text = @"\u0073k-Sample+key/0123";
        for (var level = 0; level < levels; level++)
        {
            text = $$"""{"error":"{{text.Replace(@"\", @"\\").Replace("\"", "\\\"")}}"}""";
        }

        Assert.True(Finds(Key, text));
    }

    [Theory]
    [InlineData("")]
    [InlineData("{}")]
    [InlineData("""{"answers":{"answer":{"type":"noul","noul":0.9}},"usage":{"input_tokens":12}}""")]
    [InlineData("""{"text":"line\nline\ttab \"quoted\" C:\\sample\\new\\u0041 ^\\d+\\.\\w*$ \ud83d\ude00 \u00e4"}""")]
    [InlineData("""{"text":"{\"text\":\"{\\\"text\\\":\\\"C:\\\\\\\\sample\\\"}\"}"}""")]
    [InlineData("""{"text":"\ud800"}""")]
    [InlineData("""\""")]
    [InlineData("""\u""")]
    [InlineData("""\u00""")]
    [InlineData("""\q\u12\""")]
    [InlineData("""sk-Sample+key/012\u0034""")]
    [InlineData("""sk-Sample+key\n/0123""")]
    public void An_ordinary_answer_is_not_held_back(string text) => Assert.False(Finds(Key, text));

    /// <summary>A row of backslashes is an ordinary text, such as a drawing, and halves each time it is resolved.</summary>
    [Theory]
    [InlineData(64)]
    [InlineData(1_000_000)]
    public void A_row_of_backslashes_is_not_held_back(int length) => Assert.False(Finds(Key, new string('\\', length)));

    [Fact]
    public void The_largest_answer_can_be_all_backslashes()
    {
        Assert.False(Finds(Key, new string('\\', (int)ForwardLimits.Default.MaxResponseBytes)));
    }

    /// <summary>Each level costs an upstream only five bytes, so an answer could ask for a million of them.</summary>
    [Fact]
    public void Escapes_with_too_many_levels_are_held_back()
    {
        Assert.False(Finds(Key, Nested(JsonEscapes.MaxPasses)));
        Assert.True(Finds(Key, Nested(JsonEscapes.MaxPasses + 1)));
        Assert.True(Finds(Key, Nested(100_000)));

        static string Nested(int levels) => @"\" + string.Concat(Enumerable.Repeat("u005c", levels - 1)) + "n";
    }

    [Theory]
    [InlineData(@"\u0073k-Sample+key/0123")]
    [InlineData(@"\u0073k-sample")]
    [InlineData(@"\\\\\\\\")]
    public void Nothing_stays_in_the_buffer(string text)
    {
        var pool = new RecordingPool();

        JsonEscapes.AnyReading(Encoding.UTF8.GetBytes(text), pool, bytes => Contains(bytes, Key));

        pool.RequireCleared();
    }

    private static bool Finds(string key, string text) =>
        JsonEscapes.AnyReading(Encoding.UTF8.GetBytes(text), ArrayPool<byte>.Shared, bytes => Contains(bytes, key));

    private static bool Contains(ReadOnlySpan<byte> bytes, string key) => bytes.IndexOf(Encoding.ASCII.GetBytes(key)) >= 0;
}
