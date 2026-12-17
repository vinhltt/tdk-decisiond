namespace Tdkd.Broker.Commands;

/// <summary>Breaks sentences between words, because a terminal breaks them anywhere.</summary>
internal static class WrappedText
{
    /// <summary>Fits a terminal of 80 columns, with the two columns that help uses as its margin.</summary>
    public const int Width = 78;

    public static IEnumerable<string> Lines(string sentence)
    {
        var line = "";
        foreach (var word in sentence.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.Length > 0 && line.Length + 1 + word.Length > Width)
            {
                yield return line;
                line = "";
            }

            line = line.Length == 0 ? word : $"{line} {word}";
        }

        yield return line;
    }
}
