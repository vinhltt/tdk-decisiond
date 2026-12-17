using Tdkd.Client.Skill;
using Tdkd.Contracts;
using Tdkd.TestSupport;

namespace Tdkd.Client.Tests.Skill;

public class SkillInstallTests : IDisposable
{
    private static readonly string Source = RepositoryRoot.PathOf("skills", "tdkd");

    private readonly ClientHarness _harness = new();

    public void Dispose() => _harness.Dispose();

    [Theory]
    [InlineData("claude", ".claude")]
    [InlineData("codex", ".agents")]
    [InlineData("agents", ".agents")]
    public void The_skill_goes_into_the_project_folder_of_the_agent(string agent, string folder)
    {
        var result = _harness.Run("skill", "install", "--agent", agent);

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        AssertSameAsSource(Path.Combine(_harness.WorkingDirectory, folder, "skills", "tdkd"));
        Assert.False(Directory.Exists(Path.Combine(_harness.User.Home, folder)));
    }

    [Theory]
    [InlineData("claude", ".claude")]
    [InlineData("codex", ".agents")]
    [InlineData("agents", ".agents")]
    public void With_global_the_skill_goes_into_the_home_folder(string agent, string folder)
    {
        var result = _harness.Run("skill", "install", "--agent", agent, "--global");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        AssertSameAsSource(Path.Combine(_harness.User.Home, folder, "skills", "tdkd"));
        Assert.Empty(Directory.EnumerateFileSystemEntries(_harness.WorkingDirectory));
    }

    [Fact]
    public void Installing_twice_changes_nothing_and_leaves_no_temporary_file()
    {
        _harness.Run("skill", "install", "--agent", "claude");
        var second = _harness.Run("skill", "install", "--agent", "claude");

        Assert.Equal(ExitCodes.Success, second.ExitCode);
        Assert.DoesNotContain("written:", second.Output);
        Assert.Contains("unchanged: SKILL.md", second.Output);
        var folder = Path.Combine(_harness.WorkingDirectory, ".claude", "skills", "tdkd");
        AssertSameAsSource(folder);
        Assert.Empty(Directory.EnumerateFiles(folder, "*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public void A_file_edited_by_hand_is_kept_and_nothing_else_is_written()
    {
        var folder = Path.Combine(_harness.WorkingDirectory, ".claude", "skills", "tdkd");
        ClientHarness.WriteFile(Path.Combine(folder, "references", "errors.md"), "my own notes\n");

        var result = _harness.Run("skill", "install", "--agent", "claude");

        Assert.Equal(ExitCodes.InvalidUsage, result.ExitCode);
        Assert.Contains("references/errors.md", result.Error);
        Assert.Contains("--force", result.Error);
        Assert.Equal("my own notes\n", File.ReadAllText(Path.Combine(folder, "references", "errors.md")));
        Assert.False(File.Exists(Path.Combine(folder, "SKILL.md")));
    }

    [Fact]
    public void Force_replaces_a_file_edited_by_hand()
    {
        var folder = Path.Combine(_harness.WorkingDirectory, ".claude", "skills", "tdkd");
        ClientHarness.WriteFile(Path.Combine(folder, "SKILL.md"), "my own notes\n");
        ClientHarness.WriteFile(Path.Combine(folder, "notes.txt"), "not part of the skill\n");

        var result = _harness.Run("skill", "install", "--agent", "claude", "--force");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Contains("written: SKILL.md", result.Output);
        AssertSameAsSource(folder, ignore: "notes.txt");
        Assert.Equal("not part of the skill\n", File.ReadAllText(Path.Combine(folder, "notes.txt")));
    }

    [Fact]
    public void A_linked_skill_folder_is_refused_and_its_target_is_untouched()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Creating a link needs a privilege on Windows");
        var outside = Directory.CreateDirectory(_harness.PathOf("outside")).FullName;
        var skills = Directory.CreateDirectory(Path.Combine(_harness.WorkingDirectory, ".claude", "skills")).FullName;
        Directory.CreateSymbolicLink(Path.Combine(skills, "tdkd"), outside);

        var result = _harness.Run("skill", "install", "--agent", "claude");

        Assert.Equal(ExitCodes.InvalidUsage, result.ExitCode);
        Assert.Contains("is a link", result.Error);
        Assert.Empty(Directory.EnumerateFileSystemEntries(outside));
    }

    [Fact]
    public void A_dangling_link_in_place_of_the_references_folder_is_refused()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Creating a link needs a privilege on Windows");
        var folder = Directory.CreateDirectory(Path.Combine(_harness.WorkingDirectory, ".agents", "skills", "tdkd")).FullName;
        var missing = _harness.PathOf("missing");
        Directory.CreateSymbolicLink(Path.Combine(folder, "references"), missing);

        var result = _harness.Run("skill", "install", "--agent", "agents");

        Assert.Equal(ExitCodes.InvalidUsage, result.ExitCode);
        Assert.False(Path.Exists(missing));
        Assert.False(File.Exists(Path.Combine(folder, "SKILL.md")));
    }

    [Fact]
    public void A_dangling_link_in_place_of_a_file_is_kept_and_its_target_is_not_created()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Creating a link needs a privilege on Windows");
        var folder = Directory.CreateDirectory(Path.Combine(_harness.WorkingDirectory, ".claude", "skills", "tdkd")).FullName;
        var missing = _harness.PathOf("missing.md");
        File.CreateSymbolicLink(Path.Combine(folder, "SKILL.md"), missing);

        var result = _harness.Run("skill", "install", "--agent", "claude");

        Assert.Equal(ExitCodes.InvalidUsage, result.ExitCode);
        Assert.Contains("SKILL.md", result.Error);
        Assert.False(File.Exists(missing));
    }

    [Fact]
    public void Force_replaces_a_linked_file_without_writing_through_it()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Creating a link needs a privilege on Windows");
        var folder = Directory.CreateDirectory(Path.Combine(_harness.WorkingDirectory, ".claude", "skills", "tdkd")).FullName;
        var target = _harness.PathOf("target.md");
        File.WriteAllText(target, "belongs to someone else\n");
        File.CreateSymbolicLink(Path.Combine(folder, "SKILL.md"), target);

        var result = _harness.Run("skill", "install", "--agent", "claude", "--force");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Equal("belongs to someone else\n", File.ReadAllText(target));
        Assert.Null(new FileInfo(Path.Combine(folder, "SKILL.md")).LinkTarget);
        AssertSameAsSource(folder);
    }

    [Fact]
    public void A_linked_folder_above_the_skill_folder_is_allowed()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Creating a link needs a privilege on Windows");
        var settings = Directory.CreateDirectory(_harness.PathOf("dotfiles", "claude")).FullName;
        Directory.CreateSymbolicLink(Path.Combine(_harness.WorkingDirectory, ".claude"), settings);

        var result = _harness.Run("skill", "install", "--agent", "claude");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        AssertSameAsSource(Path.Combine(settings, "skills", "tdkd"));
    }

    [Fact]
    public void A_folder_in_place_of_a_file_is_reported_without_a_crash()
    {
        var folder = Path.Combine(_harness.WorkingDirectory, ".claude", "skills", "tdkd");
        Directory.CreateDirectory(Path.Combine(folder, "SKILL.md"));

        var result = _harness.Run("skill", "install", "--agent", "claude");

        Assert.Equal(ExitCodes.InvalidUsage, result.ExitCode);
        Assert.Contains("cannot write the skill", result.Error);
    }

    [Fact]
    public void Global_without_a_known_home_folder_is_refused()
    {
        _harness.User = _harness.User with { Home = "" };

        var result = _harness.Run("skill", "install", "--agent", "claude", "--global");

        Assert.Equal(ExitCodes.InvalidUsage, result.ExitCode);
        Assert.Contains("home folder", result.Error);
    }

    [Fact]
    public void Print_starts_with_the_front_matter_and_names_every_other_file()
    {
        var result = _harness.Run("skill", "print");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.StartsWith("---\nname: tdkd\n", result.Output.ReplaceLineEndings("\n"));
        Assert.Equal(File.ReadAllText(Path.Combine(Source, "SKILL.md")).ReplaceLineEndings("\n"),
            result.Output.ReplaceLineEndings("\n")[..File.ReadAllText(Path.Combine(Source, "SKILL.md")).ReplaceLineEndings("\n").Length]);
        foreach (var file in EmbeddedSkill.Files.Where(file => file != "SKILL.md"))
        {
            Assert.Contains($"===== {file} =====", result.Output);
            Assert.Contains(File.ReadAllText(Path.Combine(Source, file)).ReplaceLineEndings("\n"), result.Output.ReplaceLineEndings("\n"));
        }
    }

    private static void AssertSameAsSource(string folder, string? ignore = null)
    {
        var expected = Directory.EnumerateFiles(Source, "*", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(Source, file))
            .Order(StringComparer.Ordinal)
            .ToList();
        var actual = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(folder, file))
            .Where(file => file != ignore)
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.Equal(expected, actual);
        Assert.All(expected, file => Assert.Equal(File.ReadAllBytes(Path.Combine(Source, file)), File.ReadAllBytes(Path.Combine(folder, file))));
    }
}
