using System.CommandLine;
using Tdkd.Client.Commands;

namespace Tdkd.Client.Skill;

internal static class SkillPrintCommand
{
    public static Command Create()
    {
        var command = new Command("print", "Print the skill to standard output");
        command.SetAction(PendingCommand.Run);
        return command;
    }
}
