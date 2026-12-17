namespace Tdkd.Broker.Commands;

/// <summary>Prints rows in aligned columns.</summary>
internal static class TextTable
{
    private const int Gap = 2;

    public static void Write(TextWriter output, string[] header, IEnumerable<string[]> rows)
    {
        List<string[]> all = [header, .. rows];
        var widths = header.Select((_, column) => all.Max(row => row[column].Length) + Gap).ToArray();
        foreach (var row in all)
        {
            output.WriteLine(string.Concat(row.Select((cell, column) => cell.PadRight(widths[column]))).TrimEnd());
        }
    }
}
