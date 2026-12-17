using System.Diagnostics;

namespace Tdkd.Vault.Passphrases;

/// <summary>The embedded word list; its source and license are in the README next to it.</summary>
internal static class Wordlist
{
    private const string ResourceName = "eff-large-wordlist.txt";

    private static readonly byte[] Text = Load();
    private static readonly Range[] Words = FindWords(Text);

    public static int Count => Words.Length;

    public static ReadOnlySpan<byte> Word(int index) => Text.AsSpan(Words[index]);

    internal static Stream OpenResource() =>
        typeof(Wordlist).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new UnreachableException("The word list is not embedded");

    private static byte[] Load()
    {
        using var stream = OpenResource();
        var text = new byte[stream.Length];
        stream.ReadExactly(text);
        return text;
    }

    /// <summary>Each line is five dice, a tab and the word.</summary>
    private static Range[] FindWords(byte[] text)
    {
        var words = new List<Range>();
        foreach (var line in text.AsSpan().Split((byte)'\n'))
        {
            var tab = text.AsSpan(line).IndexOf((byte)'\t');
            if (tab >= 0)
            {
                words.Add((line.Start.Value + tab + 1)..line.End);
            }
        }

        return [.. words];
    }
}
