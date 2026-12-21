using System.Runtime.Versioning;

namespace Tdkd.Broker.Update;

/// <summary>What the system goes through when it looks up a path.</summary>
/// <param name="Folders">
/// Every folder in which it looks for a name, the two dots included, without links in its path. The last one comes first.
/// </param>
/// <param name="Links">Every link that it follows.</param>
[UnsupportedOSPlatform("windows")]
internal sealed record PathLookup(IReadOnlyList<string> Folders, IReadOnlyList<string> Links)
{
    private const int MaxLinks = 40;

    /// <exception cref="IOException">The path has more links than the system follows.</exception>
    public static PathLookup Of(string path)
    {
        var pending = new Stack<string>();
        // Path.GetFullPath would take the two dots away together with the folder before them, and the system looks into that one.
        Push(Path.Combine(Environment.CurrentDirectory, path));
        var (folders, links) = (new List<string>(), new List<string>());
        var current = "/";
        while (pending.TryPop(out var part))
        {
            if (part == ".")
            {
                continue;
            }

            folders.Add(current);
            if (part == "..")
            {
                current = Path.GetDirectoryName(current) ?? "/";
                continue;
            }

            var next = Path.Combine(current, part);
            if (new FileInfo(next).LinkTarget is not { } target)
            {
                current = next;
                continue;
            }

            links.Add(next);
            if (links.Count > MaxLinks)
            {
                throw new IOException($"{path}: too many links");
            }

            if (Path.IsPathRooted(target))
            {
                current = "/";
            }

            Push(target);
        }

        return new PathLookup([.. Enumerable.Reverse(folders).Distinct()], links);

        void Push(string names)
        {
            foreach (var name in names.Split('/', StringSplitOptions.RemoveEmptyEntries).Reverse())
            {
                pending.Push(name);
            }
        }
    }
}
