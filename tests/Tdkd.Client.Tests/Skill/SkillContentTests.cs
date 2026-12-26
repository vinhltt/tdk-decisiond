using System.CommandLine;
using System.Text.RegularExpressions;
using Tdkd.Contracts;
using Tdkd.Contracts.Protocol;
using Tdkd.TestSupport;

namespace Tdkd.Client.Tests.Skill;

/// <summary>Keeps the skill in step with the commands, flags and exit codes of this build.</summary>
public partial class SkillContentTests
{
    private const string AgentSection = "Commands the agent runs";
    private const string UserSection = "Commands only the user runs";
    private const int MaxMainFileWords = 2000;

    private static readonly string Folder = RepositoryRoot.PathOf("skills", "tdkd");
    private static readonly string[] BuiltInFlags = ["--help", "-h", "-?", "--version"];

    [GeneratedRegex(@"^\|\s*(?<code>\d+)\s*\|\s*(?<name>\w+)\s*\|", RegexOptions.Multiline)]
    private static partial Regex ExitCodeRow();

    [GeneratedRegex(@"`(?<code>[^`\n]+)`")]
    private static partial Regex InlineCode();

    [GeneratedRegex(@"```[^\n]*\n(?<body>.*?)```", RegexOptions.Singleline)]
    private static partial Regex Fence();

    [Fact]
    public void The_skill_folder_holds_only_markdown_files()
    {
        var others = Directory.EnumerateFiles(Folder, "*", SearchOption.AllDirectories)
            .Where(file => !file.EndsWith(".md", StringComparison.Ordinal));

        Assert.Empty(others);
    }

    [Fact]
    public void The_main_file_names_the_skill_and_stays_short()
    {
        var text = Read("SKILL.md");
        var frontMatter = Regex.Match(text, @"\A---\n(?<body>.*?)\n---\n", RegexOptions.Singleline);

        Assert.True(frontMatter.Success);
        Assert.Matches(@"(?m)^name: tdkd$", frontMatter.Groups["body"].Value);
        Assert.Matches(@"(?m)^description: This skill should be used when ", frontMatter.Groups["body"].Value);
        Assert.InRange(text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length, 1, MaxMainFileWords);
    }

    /// <summary>
    /// The agents read it as YAML. There, each of these in a value without quotes makes the whole block invalid or ends the value
    /// early, and the agent does not find the skill.
    /// </summary>
    [Fact]
    public void The_front_matter_holds_only_plain_values_that_YAML_can_read()
    {
        var lines = Read("SKILL.md").Split('\n').Skip(1).TakeWhile(line => line != "---").ToList();

        Assert.Equal(["name", "description"], lines.Select(line => line.Split(':')[0]));
        Assert.All(lines, line =>
        {
            var value = line[(line.IndexOf(':') + 1)..];
            Assert.Matches(@"\A [A-Za-z0-9].*[^\s:]\z", value);
            Assert.DoesNotContain(": ", value);
            Assert.DoesNotContain(" #", value);
        });
    }

    [Fact]
    public void Every_file_the_main_file_points_to_exists()
    {
        var pointed = Regex.Matches(Read("SKILL.md"), @"references/[\w-]+\.md").Select(match => match.Value).Distinct().ToList();

        Assert.NotEmpty(pointed);
        Assert.All(pointed, file => Assert.True(File.Exists(Path.Combine(Folder, file)), file));
    }

    [Fact]
    public void The_exit_code_table_lists_every_exit_code_and_nothing_else()
    {
        var listed = ExitCodeRow().Matches(Read("references/errors.md"))
            .Select(row => (Code: int.Parse(row.Groups["code"].Value), Name: row.Groups["name"].Value))
            .ToList();

        Assert.Equal(ExitCodes.All.Select(info => (info.Code, info.Name)).Order(), listed.Order());
    }

    [Fact]
    public void The_exit_code_table_gives_the_exceptional_action_of_a_withheld_answer()
    {
        var row = Read("references/errors.md").Split('\n').Single(line => line.StartsWith("| 40 |", StringComparison.Ordinal));

        Assert.Contains(BrokerErrorCodes.UpstreamResponseWithheld, row);
    }

    [Fact]
    public void Every_client_command_and_flag_in_the_skill_exists()
    {
        var root = ClientCommandLine.CreateRoot();
        var allFlags = AllOptions(root).ToHashSet();
        var checkedCommands = 0;

        foreach (var file in Directory.EnumerateFiles(Folder, "*.md", SearchOption.AllDirectories))
        {
            foreach (var snippet in Snippets(File.ReadAllText(file)))
            {
                var words = Tokens(snippet);
                if (words is ["tdkd", ..])
                {
                    CheckCommand(root, words, Path.GetRelativePath(Folder, file));
                    checkedCommands++;
                }
                else if (words.Count > 0 && words.All(word => word.StartsWith('-')))
                {
                    Assert.All(words, flag => Assert.True(allFlags.Contains(flag) || BuiltInFlags.Contains(flag), $"{flag} in {file}"));
                }
            }
        }

        Assert.True(checkedCommands >= 8, $"Only {checkedCommands} commands were found in the skill");
    }

    [Fact]
    public void The_agent_runs_exactly_the_client_commands_that_ask_a_model_or_report()
    {
        var section = Section(Read("SKILL.md"), AgentSection);
        var mentioned = Snippets(section)
            .Select(Tokens)
            .Where(words => words is ["tdkd", _, ..] && !IsNotACommandName(words[1]))
            .Select(words => words[1])
            .ToHashSet();
        var commands = ClientCommandLine.CreateRoot().Subcommands.Select(command => command.Name).Where(name => name != "skill");

        Assert.Equal(commands.Order(), mentioned.Order());
        Assert.DoesNotContain("tdkd-broker", section);
    }

    [Fact]
    public void Each_row_of_the_command_table_lists_exactly_the_flags_of_its_command()
    {
        var rows = Section(Read("SKILL.md"), AgentSection).Split('\n')
            .Where(line => line.StartsWith("| `tdkd ", StringComparison.Ordinal))
            .Select(line => line.Split('|').Select(cell => cell.Trim()).ToList())
            .ToList();
        var commands = ClientCommandLine.CreateRoot().Subcommands.Where(command => command.Name != "skill").ToList();

        Assert.Equal(commands.Select(command => command.Name).Order(), rows.Select(row => row[1].Trim('`').Split(' ')[1]).Order());
        foreach (var row in rows)
        {
            var command = commands.Single(item => item.Name == row[1].Trim('`').Split(' ')[1]);
            var listed = InlineCode().Matches(row[2]).Select(match => match.Groups["code"].Value);
            var actual = command.Options.Select(option => option.Name).Where(name => !BuiltInFlags.Contains(name));

            Assert.Equal(actual.Order(), listed.Order());
        }
    }

    /// <summary>Every place that names it speaks of the user, so an agent does not take the list for something it may change.</summary>
    [Fact]
    public void The_list_of_models_is_changed_only_by_the_user()
    {
        const string Command = "tdkd-broker profile set-models";
        var errors = Read("references/errors.md");

        Assert.Contains(Command, Section(errors, "More commands for the user"));
        Assert.All(
            Directory.EnumerateFiles(Folder, "*.md", SearchOption.AllDirectories)
                .SelectMany(File.ReadAllLines)
                .Where(line => line.Contains(Command, StringComparison.Ordinal)),
            line => Assert.True(line.StartsWith('|') || line.Contains("the user runs", StringComparison.Ordinal), line));
        Assert.Contains("change the list of models", Section(Read("SKILL.md"), "Never"));
    }

    [Fact]
    public void The_limits_for_batches_are_changed_only_by_the_user()
    {
        var errors = Read("references/errors.md");

        Assert.Contains("tdkd-broker rate-limit set", Section(errors, "More commands for the user"));
        Assert.Contains("the limits for batches", Section(Read("SKILL.md"), "Never"));
    }

    [Fact]
    public void Commands_of_the_broker_are_never_in_a_runnable_example()
    {
        foreach (var file in Directory.EnumerateFiles(Folder, "*.md", SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(file);
            Assert.All(Fence().Matches(text), block => Assert.DoesNotContain("tdkd-broker", block.Groups["body"].Value));
        }
    }

    [Fact]
    public void The_user_section_names_broker_commands_and_no_client_command()
    {
        var snippets = Snippets(Section(Read("SKILL.md"), UserSection)).Select(Tokens).ToList();

        Assert.Contains(snippets, words => words is ["tdkd-broker", "unlock", ..]);
        Assert.All(snippets, words => Assert.NotEqual("tdkd", words.FirstOrDefault()));
    }

    [Theory]
    [InlineData("sk-or-")]
    [InlineData("api_key =")]
    [InlineData("api-key =")]
    [InlineData("acme")]
    [InlineData("contoso")]
    public void The_skill_holds_no_key_and_no_real_name(string forbidden)
    {
        foreach (var file in Directory.EnumerateFiles(Folder, "*.md", SearchOption.AllDirectories))
        {
            Assert.DoesNotContain(forbidden, File.ReadAllText(file), StringComparison.OrdinalIgnoreCase);
        }
    }

    private static void CheckCommand(Command root, IReadOnlyList<string> words, string where)
    {
        var current = root;
        var inFlags = false;
        foreach (var word in words.Skip(1))
        {
            if (word.StartsWith('-'))
            {
                inFlags = true;
                var known = BuiltInFlags.Contains(word) || current.Options.Any(option => option.Name == word || option.Aliases.Contains(word));
                Assert.True(known, $"{word} is not a flag of '{current.Name}' ({where})");
            }
            else if (!inFlags && current.Subcommands.FirstOrDefault(command => command.Name == word) is { } next)
            {
                current = next;
            }
            else if (!inFlags && !IsNotACommandName(word))
            {
                Assert.Fail($"'{word}' is not a command under '{current.Name}' ({where})");
            }
        }
    }

    private static bool IsNotACommandName(string word) => word.Length == 0 || word[0] is '<' or '-' or '"' or '\'';

    private static IEnumerable<string> AllOptions(Command command) =>
        command.Options.SelectMany(option => option.Aliases.Append(option.Name))
            .Concat(command.Subcommands.SelectMany(AllOptions));

    /// <summary>Inline code, and each line of a fenced block with its continued lines joined.</summary>
    private static IEnumerable<string> Snippets(string text)
    {
        foreach (Match block in Fence().Matches(text))
        {
            foreach (var line in Regex.Replace(block.Groups["body"].Value, @"\\\n\s*", " ").Split('\n'))
            {
                if (line.Trim() is { Length: > 0 } trimmed)
                {
                    yield return trimmed;
                }
            }
        }

        foreach (Match span in InlineCode().Matches(Fence().Replace(text, "")))
        {
            yield return span.Groups["code"].Value.Trim();
        }
    }

    /// <summary>Splits on spaces outside double quotes; a quoted text stays one word with its quotes.</summary>
    private static List<string> Tokens(string snippet) =>
        Regex.Matches(snippet, "\"[^\"]*\"|\\S+").Select(match => match.Value).ToList();

    private static string Section(string text, string heading)
    {
        var start = text.IndexOf($"## {heading}\n", StringComparison.Ordinal);
        Assert.True(start >= 0, $"The skill has no section '{heading}'");
        var end = text.IndexOf("\n## ", start + 1, StringComparison.Ordinal);
        return end < 0 ? text[start..] : text[start..end];
    }

    private static string Read(string file) => File.ReadAllText(Path.Combine(Folder, file)).ReplaceLineEndings("\n");
}
