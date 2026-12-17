using System.CommandLine;

namespace Tdkd.Broker.Commands;

internal static class UnlockCommand
{
    public static Command Create()
    {
        var profiles = new Option<string[]>("--profile")
        {
            Description = "Profile to unlock; repeat for several",
            HelpName = "name",
        };
        var all = new Option<bool>("--all")
        {
            Description = "Unlock every profile in the vault",
        };
        var keyVariables = new Option<string[]>("--key-env")
        {
            Description = "Environment variable a binding may read its key from; repeat for several",
            HelpName = "variable",
        };

        var command = new Command("unlock", "Ask for the passphrase, load the keys and keep serving requests until lock")
        {
            profiles,
            all,
            keyVariables,
        };
        command.SetAction(PendingCommand.Run);
        return command;
    }
}
