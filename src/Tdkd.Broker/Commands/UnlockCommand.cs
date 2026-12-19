using System.CommandLine;
using Tdkd.Broker.Daemon;

namespace Tdkd.Broker.Commands;

internal static class UnlockCommand
{
    public static Command Create() => Create(UnlockEnvironment.ForProcess);

    /// <param name="environment">Called when the command runs, so that building the command tree touches nothing.</param>
    public static Command Create(Func<UnlockEnvironment> environment)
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
            Hidden = OperatingSystem.IsWindows(),
        };

        var command = new Command("unlock", "Ask for the passphrase, load the keys and keep serving requests until lock")
        {
            profiles,
            all,
            keyVariables,
        };
        command.SetAction(async (parsed, _) =>
        {
            var options = new UnlockOptions(
                parsed.GetValue(profiles) ?? [], parsed.GetValue(all), parsed.GetValue(keyVariables) ?? []);
            try
            {
                return await UnlockFlow.RunAsync(options, environment());
            }
            catch (UnlockRefusedException exception)
            {
                parsed.InvocationConfiguration.Error.WriteLine($"tdkd-broker: {exception.Message}");
                return exception.ExitCode;
            }
        });
        return command;
    }
}
