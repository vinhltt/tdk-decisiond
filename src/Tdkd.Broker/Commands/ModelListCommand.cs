using System.CommandLine;

namespace Tdkd.Broker.Commands;

internal static class ModelListCommand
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
            "List the allowed models",
            """
            'any' means that there is no list and every model is allowed. 'none' means that the list is empty and every
            request is refused.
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
        List<string[]> rows =
        [
            .. from profile in vault.SelectProfiles(profileName)
               from binding in profile.Bindings
               select new[] { profile.Name, binding.Name, Describe(binding.AllowedModels) },
        ];
        if (rows.Count == 0)
        {
            vault.Output.WriteLine($"There is no provider yet. Add one with '{vault.Command("key add")}'.");
            return;
        }

        TextTable.Write(vault.Output, ["PROFILE", "PROVIDER", "MODELS"], rows);
    }

    private static string Describe(List<string>? allowed) =>
        allowed is null ? "any" : allowed.Count == 0 ? "none" : string.Join(", ", allowed);
}
