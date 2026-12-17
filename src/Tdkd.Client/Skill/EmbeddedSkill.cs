using System.Reflection;

namespace Tdkd.Client.Skill;

/// <summary>The skill files compiled into this binary, byte for byte as they are in the repository.</summary>
internal static class EmbeddedSkill
{
    private const string Root = "skills/tdkd/";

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
}
