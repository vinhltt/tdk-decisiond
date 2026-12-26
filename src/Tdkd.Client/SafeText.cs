using System.Globalization;
using System.Text;

namespace Tdkd.Client;

/// <summary>Prepares text that came from a file, a provider or a socket for the terminal of a person or an agent.</summary>
internal static class SafeText
{
    private const int DefaultLength = 300;

    /// <summary>
    /// Returns one line of limited length without control or invisible characters, so that foreign text can neither drive the
    /// terminal nor pass for a line this program printed.
    /// </summary>
    /// <param name="maxLength">Where the text is cut; what is missing is marked with three dots.</param>
    public static string OneLine(string text, int maxLength = DefaultLength)
    {
        var line = new StringBuilder();
        foreach (var rune in text.EnumerateRunes())
        {
            if (line.Length >= maxLength)
            {
                return line.Append("...").ToString();
            }

            line.Append(IsHidden(rune) ? " " : rune.ToString());
        }

        return line.ToString().Trim();
    }

    private static bool IsHidden(Rune rune) =>
        Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format
            or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator
            or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned
        || IsInvisibleLetterOrMark(rune.Value);

    /// <summary>Characters that show nothing although their category is one of letters, marks or symbols.</summary>
    private static bool IsInvisibleLetterOrMark(int value) => value is
        0x034F // combining grapheme joiner
        or 0x115F or 0x1160 or 0x3164 or 0xFFA0 // Hangul fillers
        or 0x17B4 or 0x17B5 // Khmer inherent vowels
        or (>= 0x180B and <= 0x180F) or (>= 0xFE00 and <= 0xFE0F) or (>= 0xE0100 and <= 0xE01EF) // variation selectors
        or 0x2800; // empty Braille pattern
}
