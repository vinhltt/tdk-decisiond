using System.Globalization;
using System.Text;

namespace Tdkd.Client;

/// <summary>Prepares text that came from a file, a provider or a socket for the terminal of a person or an agent.</summary>
internal static class SafeText
{
    private const int MaxLength = 300;

    /// <summary>
    /// Returns one line of limited length without control or invisible characters, so that foreign text can neither drive the
    /// terminal nor pass for a line this program printed.
    /// </summary>
    public static string OneLine(string text)
    {
        var line = new StringBuilder();
        foreach (var rune in text.EnumerateRunes())
        {
            if (line.Length >= MaxLength)
            {
                return line.Append("...").ToString();
            }

            var isHidden = Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format
                or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator;
            line.Append(isHidden ? " " : rune.ToString());
        }

        return line.ToString().Trim();
    }
}
