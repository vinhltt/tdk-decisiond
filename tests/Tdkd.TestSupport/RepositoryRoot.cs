namespace Tdkd.TestSupport;

/// <summary>The checkout the tests were built from.</summary>
public static class RepositoryRoot
{
    private static readonly Lazy<string> Root = new(Find);

    public static string PathOf(params string[] parts) => Path.Combine([Root.Value, .. parts]);

    private static string Find()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "tdk-decisiond.slnx")))
            {
                return folder.FullName;
            }
        }

        throw new InvalidOperationException($"No checkout contains {AppContext.BaseDirectory}");
    }
}
