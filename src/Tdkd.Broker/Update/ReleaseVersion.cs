namespace Tdkd.Broker.Update;

/// <summary>Versions of releases: exactly three plain numbers. Builds that are no release add a suffix, such as 0.0.0-dev.</summary>
internal static class ReleaseVersion
{
    /// <summary>Returns null for everything but three plain numbers such as <c>1.2.3</c>.</summary>
    public static Version? Parse(string text) =>
        Version.TryParse(text, out var version) && version is { Build: >= 0, Revision: -1 } && version.ToString() == text
            ? version
            : null;

    /// <summary>
    /// True when <paramref name="installed"/>, as a program prints it, comes after <paramref name="release"/>. A build with a
    /// suffix comes before the release with the same numbers.
    /// </summary>
    public static bool IsNewer(string installed, Version release) =>
        Parse(installed.Split('-', 2)[0]) is { } numbers && numbers > release;
}
