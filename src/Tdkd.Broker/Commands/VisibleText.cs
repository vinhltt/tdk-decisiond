using System.Globalization;
using System.Text;

namespace Tdkd.Broker.Commands;

/// <summary>Shows text that came from a file or a command line without letting it drive or fool the terminal.</summary>
internal static class VisibleText
{
    /// <summary>Returns the text with control and invisible characters written as <c>\u{...}</c>.</summary>
    public static string Of(string text)
    {
        var visible = new StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes())
        {
            if (IsHidden(rune))
            {
                visible.Append("\\u{").Append(rune.Value.ToString("x", CultureInfo.InvariantCulture)).Append('}');
            }
            else
            {
                visible.Append(rune);
            }
        }

        return visible.ToString();
    }

    /// <summary>The same in double quotes, so that spaces and the end of the text can be seen.</summary>
    public static string Quoted(string text) => $"\"{Of(text).Replace("\"", "\\\"", StringComparison.Ordinal)}\"";

    private static bool IsHidden(Rune rune) => Rune.GetUnicodeCategory(rune) is
        UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator
        or UnicodeCategory.ParagraphSeparator or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned;
}
