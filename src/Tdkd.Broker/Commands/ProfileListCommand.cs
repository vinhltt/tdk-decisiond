using System.CommandLine;
using Tdkd.Vault.Payload;

namespace Tdkd.Broker.Commands;

internal static class ProfileListCommand
{
    public static Command Create(Func<CommandEnvironment> environment)
    {
        var command = new DocumentedCommand(
            "list",
            "List the profiles in the vault",
            """
            Shows for each profile whether it is the default one, and its providers and endpoints.

            tdkd uses the default profile when no option, variable, directory or project file names another one.
            """);
        command.SetAction((parsed, _) =>
        {
            var surroundings = environment();
            return OpenVault.RunAsync(parsed, surroundings, vault =>
            {
                var config = UserConfigFile.Load(surroundings.Paths.ConfigFile);
                if (vault.Payload.Profiles.Count == 0)
                {
                    vault.Output.WriteLine("The vault has no profile yet. Create one with 'tdkd-broker profile add <name>'.");
                    return;
                }

                TextTable.Write(
                    vault.Output,
                    ["PROFILE", "DEFAULT", "PROVIDERS"],
                    vault.Payload.Profiles.Select(profile =>
                        new[] { profile.Name, profile.Name == config.DefaultProfile ? "yes" : "no", Describe(profile) }));
            });
        });
        return command;
    }

    private static string Describe(VaultProfile profile) => profile.Bindings.Count == 0
        ? "none"
        : string.Join(", ", profile.Bindings.Select(binding =>
            binding.Name == profile.DefaultBinding ? $"{binding.Name} (default)" : binding.Name));
}
