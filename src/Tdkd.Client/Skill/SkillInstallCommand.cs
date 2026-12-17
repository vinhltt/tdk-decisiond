using System.CommandLine;
using Tdkd.Contracts;

namespace Tdkd.Client.Skill;

internal static class SkillInstallCommand
{
    public static Command Create(ClientContext context)
    {
        var agent = new Option<string>("--agent")
        {
            Description = "Agent to install the skill for. codex and agents use the same folder, .agents/skills",
            Required = true,
        };
        agent.AcceptOnlyFromAmong("claude", "codex", "agents");
        var forUser = new Option<bool>("--global")
        {
            Description = "Install for every project of this user instead of the current one",
        };
        var force = new Option<bool>("--force")
        {
            Description = "Overwrite skill files that differ from this version's files, whether edited by hand or written by another version of tdkd",
        };

        var command = new Command("install", "Write the skill into the folder where an agent looks for skills")
        {
            agent,
            forUser,
            force,
        };
        command.SetAction(parsed => Run(
            context, parsed.InvocationConfiguration.Output, parsed.GetRequiredValue(agent), parsed.GetValue(forUser), parsed.GetValue(force)));
        return command;
    }

    private static int Run(ClientContext context, TextWriter output, string agent, bool forUser, bool force)
    {
        var baseDirectory = forUser ? context.User.Home : context.CurrentDirectory();
        if (string.IsNullOrWhiteSpace(baseDirectory))
        {
            throw new ClientException(ExitCodes.InvalidUsage, "the home folder of this user is not known, so there is nowhere to install");
        }

        var folder = SkillInstaller.FolderFor(agent, baseDirectory);
        var result = SkillInstaller.Install(folder, force);
        foreach (var file in result.Written)
        {
            output.WriteLine($"written: {file}");
        }

        foreach (var file in result.Unchanged)
        {
            output.WriteLine($"unchanged: {file}");
        }

        output.WriteLine($"skill installed in {folder}");
        return ExitCodes.Success;
    }
}
