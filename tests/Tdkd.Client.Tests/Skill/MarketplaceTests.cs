using System.Text.Json;
using System.Text.RegularExpressions;
using Tdkd.TestSupport;

namespace Tdkd.Client.Tests.Skill;

/// <summary>
/// Claude Code, Codex and OMP install the skill from one catalog on the default branch. It names a release tag, so that the
/// skill an agent reads describes the programs of that release.
/// </summary>
public sealed partial class MarketplaceTests
{
    private const string Repository = "https://github.com/vinhltt/tdk-decisions.git";

    [GeneratedRegex(@"^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$")]
    private static partial Regex Version();

    [GeneratedRegex("^[0-9a-f]{40}$")]
    private static partial Regex CommitId();

    [Fact]
    public void The_only_plugin_is_the_skill_at_a_release_tag()
    {
        using var catalog = JsonDocument.Parse(File.ReadAllText(RepositoryRoot.PathOf(".claude-plugin", "marketplace.json")));

        var plugin = Assert.Single(catalog.RootElement.GetProperty("plugins").EnumerateArray());
        Assert.Equal("tdkd", plugin.GetProperty("name").GetString());
        var version = plugin.GetProperty("version").GetString()!;
        Assert.Matches(Version(), version);
        var source = plugin.GetProperty("source");
        // Codex skips a source of the kind "github" without an error, so the source is a plain git URL.
        Assert.Equal("url", source.GetProperty("source").GetString());
        Assert.Equal(Repository, source.GetProperty("url").GetString());
        Assert.Equal($"v{version}", source.GetProperty("ref").GetString());
        Assert.Matches(CommitId(), source.GetProperty("sha").GetString());
    }

    /// <summary>Codex and OMP read these first, and would not see the catalog of Claude Code.</summary>
    [Theory]
    [InlineData(".agents", "plugins", "marketplace.json")]
    [InlineData(".omp-plugin", "marketplace.json")]
    public void No_other_catalog_takes_its_place(params string[] path) =>
        Assert.False(File.Exists(RepositoryRoot.PathOf(path)), string.Join('/', path));

    /// <summary>The plugin is the whole repository, so anything else that a harness loads from its root would come along.</summary>
    [Theory]
    [InlineData("agents")]
    [InlineData("commands")]
    [InlineData("hooks")]
    [InlineData("bin")]
    [InlineData(".mcp.json")]
    [InlineData(".claude-plugin/plugin.json")]
    public void The_root_holds_no_other_part_of_a_plugin(string path)
    {
        var full = RepositoryRoot.PathOf(path.Split('/'));

        Assert.False(File.Exists(full) || Directory.Exists(full), path);
    }
}
