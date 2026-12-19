using System.Text;

namespace Tdkd.TestSupport;

/// <summary>Reads a file that another program still writes. On Windows, the usual way to open a file would be refused.</summary>
public static class SharedFile
{
    public static byte[] ReadAllBytes(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var content = new MemoryStream();
        file.CopyTo(content);
        return content.ToArray();
    }

    public static string ReadAllText(string path) => Encoding.UTF8.GetString(ReadAllBytes(path));

    /// <summary>The lines of the file, without the empty one behind the last line break.</summary>
    public static string[] ReadLines(string path) =>
        ReadAllText(path).ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);
}
