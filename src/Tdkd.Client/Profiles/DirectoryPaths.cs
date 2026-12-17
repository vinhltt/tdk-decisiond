using Tdkd.Contracts.Configuration;

namespace Tdkd.Client.Profiles;

/// <summary>Compares directories by what they are, not by how their path was written.</summary>
internal static class DirectoryPaths
{
    private const int MaxLinks = 40; // The limit of the Linux kernel.

    /// <summary>
    /// Returns the path with every symbolic link in it resolved. Parts that do not exist stay as they are.
    /// </summary>
    /// <param name="path">An absolute path.</param>
    public static string Resolve(string path) => Resolve(path, MaxLinks);

    /// <summary>True when <paramref name="directory"/> is <paramref name="parent"/> or lies below it.</summary>
    public static bool Contains(string parent, string directory, OsFamily os)
    {
        var prefix = Path.EndsInDirectorySeparator(parent) ? parent : parent + Path.DirectorySeparatorChar;
        var candidate = Path.EndsInDirectorySeparator(directory) ? directory : directory + Path.DirectorySeparatorChar;
        return candidate.StartsWith(
            prefix, os == OsFamily.Linux ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
    }

    private static string Resolve(string path, int linksLeft)
    {
        var full = Path.GetFullPath(path);
        var resolved = Path.GetPathRoot(full)!;
        foreach (var part in full[resolved.Length..].Split(
            Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            resolved = Path.Combine(resolved, part);
            if (linksLeft > 0 && TargetOf(resolved) is { } target)
            {
                linksLeft--;
                resolved = Resolve(target, linksLeft);
            }
        }

        return resolved;
    }

    private static string? TargetOf(string path)
    {
        try
        {
            return new DirectoryInfo(path).ResolveLinkTarget(returnFinalTarget: false)?.FullName;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
