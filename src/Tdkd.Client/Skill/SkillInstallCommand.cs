using System.CommandLine;
using Tdkd.Client.Commands;

namespace Tdkd.Client.Skill;

internal static class SkillInstallCommand
{
    public static Command Create()
    {
        var agent = new Option<string>("--agent")
        {
            Description = "Agent to install the skill for",
            Required = true,
        };
        agent.AcceptOnlyFromAmong("claude", "codex", "agents");
        var forUser = new Option<bool>("--global")
        {
            Description = "Install for every project of this user instead of the current one",
        };
        var force = new Option<bool>("--force")
        {
            Description = "Overwrite skill files that were edited by hand",
        };

        var command = new Command("install", "Write the skill into the folder where an agent looks for skills")
        {
            agent,
            forUser,
            force,
        };
        command.SetAction(PendingCommand.Run);
        return command;
    }
}
