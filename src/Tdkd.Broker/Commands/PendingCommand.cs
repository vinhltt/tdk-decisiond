using System.CommandLine;
using System.CommandLine.Parsing;
using Tdkd.Contracts;

namespace Tdkd.Broker.Commands;

/// <summary>Action of a command that is registered but has no behavior yet.</summary>
internal static class PendingCommand
{
    public static int Run(ParseResult parsed)
    {
        var path = new List<string>();
        for (SymbolResult? result = parsed.CommandResult; result is CommandResult command; result = result.Parent)
        {
            path.Insert(0, command.Command is RootCommand ? "tdkd-broker" : command.Command.Name);
        }

        parsed.InvocationConfiguration.Error.WriteLine($"{string.Join(' ', path)}: not implemented yet");
        return ExitCodes.InternalError;
    }
}
