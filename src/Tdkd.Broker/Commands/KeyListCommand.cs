using System.CommandLine;
using Tdkd.Broker.KeySources;
using Tdkd.Vault.Payload;

namespace Tdkd.Broker.Commands;

internal static class KeyListCommand
{
    public static Command Create(Func<CommandEnvironment> environment)
    {
        var profile = new Option<string>("--profile")
        {
            Description = "Show only this profile",
            HelpName = "name",
        };

        var command = new DocumentedCommand(
            "list",
            "List keys by name, source and hint; never their values",
            """
            A hint is the public start of the key and its last four characters, such as sk-sample-…a1b2. Use it to find the
            key in the dashboard of its provider. For a short key it is only …, because more would give too much away.

            A key from a variable or a helper program is not in the vault, so it has no hint either.
            """)
        {
            profile,
            new ServiceOption(),
        };
        command.SetAction((parsed, _) => OpenVault.RunAsync(
            parsed, environment(), vault => List(vault, parsed.GetValue(profile))));
        return command;
    }

    private static void List(OpenVault vault, string? profileName)
    {
        var rows = new List<string[]>();
        var hasHiddenName = false;
        foreach (var profile in vault.SelectProfiles(profileName))
        {
            foreach (var binding in profile.Bindings)
            {
                if (binding.Key is { } key)
                {
                    rows.Add([profile.Name, binding.Name, KeyText.SourceOf(key), (key as StoredKey)?.Hint ?? "-"]);
                    hasHiddenName |= key is EnvironmentKey variable && !VariableName.MayBeShown(variable.Variable);
                }
            }
        }

        if (rows.Count == 0)
        {
            vault.Output.WriteLine(
                $"There is no key yet. Add one with '{vault.Command("key add --profile <name> --provider <provider>")}'.");
            return;
        }

        TextTable.Write(vault.Output, ["PROFILE", "PROVIDER", "SOURCE", "HINT"], rows);
        if (hasHiddenName)
        {
            vault.Terminal.WriteParagraph(VariableName.AdviceOnHidden);
        }
    }
}
