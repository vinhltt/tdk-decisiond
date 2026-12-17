using System.Reflection;

namespace Tdkd.Client.Skill;

/// <summary>The skill files compiled into this binary, byte for byte as they are in the repository.</summary>
internal static class EmbeddedSkill
{
    private const string Root = "skills/tdkd/";

    /// <summary>The file an agent loads first; it holds the front matter that the agent reads to find the skill.</summary>
    public const string MainFile = "SKILL.md";

    private static readonly Assembly Assembly = typeof(EmbeddedSkill).Assembly;

    /// <summary>Paths relative to the skill folder, with forward slashes, for example <c>references/errors.md</c>.</summary>
    public static IReadOnlyList<string> Files { get; } =
    [
        .. Assembly.GetManifestResourceNames()
            .Where(name => name.StartsWith(Root, StringComparison.Ordinal))
            .Select(name => name[Root.Length..])
            .Order(StringComparer.Ordinal),
    ];

    public static Stream Open(string file) =>
        Assembly.GetManifestResourceStream(Root + file)
        ?? throw new ArgumentException($"The skill has no file {file}", nameof(file));

    public static byte[] ReadAll(string file)
    {
        using var stream = Open(file);
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }
}
