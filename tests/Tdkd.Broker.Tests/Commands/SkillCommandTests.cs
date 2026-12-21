using System.CommandLine;
using System.Text.RegularExpressions;
using Tdkd.Broker.Commands;
using Tdkd.TestSupport;

namespace Tdkd.Broker.Tests.Commands;

/// <summary>An agent passes the commands of the skill on to the user, who types them as they are.</summary>
public sealed partial class SkillCommandTests
{
    [GeneratedRegex("`(?:sudo )?tdkd-broker (?<words>[^`\n]+)`")]
    private static partial Regex BrokerCommand();

    public static TheoryData<string> Commands { get; } =
    [
        .. Directory.EnumerateFiles(RepositoryRoot.PathOf("skills", "tdkd"), "*.md", SearchOption.AllDirectories)
            .SelectMany(file => BrokerCommand().Matches(File.ReadAllText(file)))
            .Select(match => match.Groups["words"].Value)
            .Distinct()
            .Order(StringComparer.Ordinal),
    ];

    [Theory]
    [MemberData(nameof(Commands))]
    public void A_broker_command_in_the_skill_is_a_valid_command_line(string words)
    {
        var root = BrokerCommandLine.CreateRoot();
        var parsed = root.Parse(words.Replace("<count>", "5").Replace('<', 's').Replace('>', 's').Split(' '));

        if (words.Contains('<') || words.Contains("--"))
        {
            Assert.Empty(parsed.Errors);
        }
        else
        {
            // Without any argument it may be only the name of a command in a sentence.
            Assert.Equal(words.Split(' ')[^1], parsed.CommandResult.Command.Name);
        }
    }
}
