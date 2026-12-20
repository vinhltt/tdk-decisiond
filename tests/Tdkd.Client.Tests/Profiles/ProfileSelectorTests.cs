using Tdkd.Client.Profiles;
using Tdkd.Contracts;
using Tdkd.Contracts.Configuration;
using Tdkd.TestSupport;

namespace Tdkd.Client.Tests.Profiles;

public sealed class ProfileSelectorTests : IDisposable
{
    private readonly TemporaryDirectory _folder = new();
    private readonly Dictionary<string, string> _variables = [];

    public void Dispose() => _folder.Dispose();

    /// <summary>Each row removes the strongest source of the row before it.</summary>
    [Theory]
    [InlineData("from-option", "from-variable", true, true, "from-option", "--profile")]
    [InlineData(null, "from-variable", true, true, "from-variable", "TDKD_PROFILE")]
    [InlineData(null, "", true, true, "from-mapping", "the mapping of")]
    [InlineData(null, null, false, true, "from-project-file", ".tdkd.json")]
    [InlineData(null, null, false, false, "from-default", "default_profile")]
    public void The_most_specific_source_wins(
        string? option, string? variable, bool isMapped, bool hasProjectFile, string expected, string source)
    {
        var project = CreateFolder("project");
        if (variable is not null)
        {
            _variables["TDKD_PROFILE"] = variable;
        }

        if (hasProjectFile)
        {
            WriteProjectFile(project, """{"profile":"from-project-file"}""");
        }

        var config = new UserConfig
        {
            DefaultProfile = "from-default",
            Projects = isMapped ? [new ProjectMapping(project, "from-mapping")] : [],
        };

        var selected = Select(config, project, option);

        Assert.Equal(expected, selected?.Name);
        Assert.Contains(source, selected!.Source);
    }

    [Fact]
    public void Without_any_source_no_profile_is_selected()
    {
        CreateFolder("project/.git");

        Assert.Null(Select(new UserConfig(), _folder.PathOf("project")));
    }

    [Fact]
    public void The_longest_mapping_that_contains_the_directory_wins()
    {
        var config = new UserConfig
        {
            Projects =
            [
                new ProjectMapping(_folder.Root, "outer"),
                new ProjectMapping(CreateFolder("work/client-a") + "/", "client-a"),
                new ProjectMapping(CreateFolder("work"), "work"),
            ],
        };

        Assert.Equal("client-a", Select(config, CreateFolder("work/client-a/src/deep"))?.Name);
        Assert.Equal("client-a", Select(config, _folder.PathOf("work", "client-a"))?.Name);
        Assert.Equal("work", Select(config, CreateFolder("work/client-ab"))?.Name);
        Assert.Equal("outer", Select(config, CreateFolder("workshop"))?.Name);
    }

    [Fact]
    public void A_mapping_of_the_root_directory_contains_everything()
    {
        var root = Path.GetPathRoot(_folder.Root)!;
        var config = new UserConfig { Projects = [new ProjectMapping(root, "everything")] };

        Assert.Equal("everything", Select(config, CreateFolder("project"))?.Name);
    }

    [Fact]
    public void A_mapping_through_a_symbolic_link_contains_the_real_directory()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Creating a link needs a privilege on Windows");
        var real = CreateFolder("real/project");
        Directory.CreateSymbolicLink(_folder.PathOf("link"), _folder.PathOf("real"));
        Directory.CreateSymbolicLink(_folder.PathOf("loop"), _folder.PathOf("loop"));
        var config = new UserConfig
        {
            Projects =
            [
                new ProjectMapping(_folder.PathOf("loop", "project"), "loop"),
                new ProjectMapping(_folder.PathOf("link", "project"), "linked"),
            ],
        };

        Assert.Equal("linked", Select(config, real)?.Name);
        Assert.Equal("linked", Select(config, _folder.PathOf("link", "project"))?.Name);
    }

    [Theory]
    [InlineData("")]
    [InlineData("two words")]
    [InlineData("line\nbreak")]
    [InlineData("tên")]
    public void An_invalid_name_fails_instead_of_giving_way_to_a_weaker_source(string name)
    {
        var failure = Assert.Throws<ClientException>(
            () => Select(new UserConfig { DefaultProfile = "from-default" }, CreateFolder("project"), name));

        Assert.Equal(ExitCodes.ProfileInvalid, failure.ExitCode);
    }

    [Fact]
    public void The_project_file_is_found_from_a_folder_below_it()
    {
        var project = CreateFolder("project");
        WriteProjectFile(project, """{"profile":"sample-dev"}""");
        CreateFolder("project/.git");

        Assert.Equal("sample-dev", Select(new UserConfig(), CreateFolder("project/src/deep"))?.Name);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_search_for_the_project_file_ends_at_the_repository(bool isWorktree)
    {
        WriteProjectFile(_folder.Root, """{"profile":"outside"}""");
        var nested = CreateFolder("repository/src");
        if (isWorktree)
        {
            File.WriteAllText(_folder.PathOf("repository", ".git"), "gitdir: sample");
        }
        else
        {
            CreateFolder("repository/.git");
        }

        Assert.Null(Select(new UserConfig(), nested));
    }

    [Theory]
    [InlineData(".agents")]
    [InlineData(".tdkd.json")]
    public void A_project_file_of_another_account_is_passed_over(string foreign)
    {
        var project = CreateFolder("project");
        CreateFolder("project/.git");
        WriteProjectFile(project, """{"profile":"outer"}""");
        WriteProjectFile(CreateFolder("project/src"), """{"profile":"inner"}""");
        var inner = _folder.PathOf("project", "src", ".agents", ".tdkd.json");
        var outer = _folder.PathOf("project", ".agents", ".tdkd.json");

        Assert.Equal(inner, ProjectProfileFile.Find(_folder.PathOf("project", "src"), _ => true));
        Assert.Equal(outer, ProjectProfileFile.Find(
            _folder.PathOf("project", "src"), path => Path.GetFileName(path) != foreign || !inner.StartsWith(path, StringComparison.Ordinal)));
        Assert.Null(ProjectProfileFile.Find(_folder.PathOf("project", "src"), path => Path.GetFileName(path) != foreign));
    }

    /// <summary>Anyone can put a file into a shared folder such as /tmp, which is above many working folders.</summary>
    [Fact]
    public void Outside_a_repository_only_the_current_folder_is_searched()
    {
        WriteProjectFile(_folder.Root, """{"profile":"outside"}""");

        Assert.Null(Select(new UserConfig(), CreateFolder("work/deep")));
        Assert.Equal("outside", Select(new UserConfig(), _folder.Root)?.Name);
    }

    [Theory]
    [InlineData("""{"profile":"sample-dev","endpoint":"x"}""")]
    [InlineData("""{"profile":"sample-dev","profile":"other"}""")]
    [InlineData("""{"Profile":"sample-dev"}""")]
    [InlineData("""{"endpoint":"x"}""")]
    [InlineData("""{"profile":1}""")]
    [InlineData("""{"profile":null}""")]
    [InlineData("""{"profile":["sample-dev"]}""")]
    [InlineData("""{"profile":""}""")]
    [InlineData("""{"profile":"a b"}""")]
    [InlineData("""{"profile":"\ud800"}""")]
    [InlineData("""{"profile":"sample-dev"}{}""")]
    [InlineData("""{"profile":"sample-dev",}""")]
    [InlineData("""["sample-dev"]""")]
    [InlineData("{}")]
    [InlineData("")]
    public void A_project_file_that_is_not_exactly_one_profile_name_is_invalid(string json)
    {
        var project = CreateFolder("project");
        WriteProjectFile(project, json);

        var failure = Assert.Throws<ClientException>(
            () => Select(new UserConfig { DefaultProfile = "from-default" }, project));

        Assert.Equal(ExitCodes.ProfileInvalid, failure.ExitCode);
        Assert.Contains(".tdkd.json", failure.Message);
    }

    [Fact]
    public void An_oversized_project_file_is_invalid_and_is_not_quoted()
    {
        var project = CreateFolder("project");
        WriteProjectFile(project, $"{{\"profile\":\"{new string('a', 5000)}\"}}");

        var failure = Assert.Throws<ClientException>(() => Select(new UserConfig(), project));

        Assert.DoesNotContain("aaaa", failure.Message);
    }

    [Fact]
    public void A_byte_order_mark_is_accepted()
    {
        var project = CreateFolder("project");
        WriteProjectFile(project, "\ufeff{\"profile\":\"sample-dev\"}");

        Assert.Equal("sample-dev", Select(new UserConfig(), project)?.Name);
    }

    private SelectedProfile? Select(UserConfig config, string directory, string? option = null) =>
        new ProfileSelector(
            UserEnvironment.Current with { Variable = name => _variables.GetValueOrDefault(name), SessionDirectory = null }, config)
            .Select(option, directory);

    private string CreateFolder(string path) => Directory.CreateDirectory(_folder.PathOf(path.Split('/'))).FullName;

    private static void WriteProjectFile(string directory, string json) =>
        ClientHarness.WriteFile(Path.Combine(directory, ".agents", ".tdkd.json"), json);
}
