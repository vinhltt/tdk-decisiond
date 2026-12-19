using System.CommandLine;
using Tdkd.Contracts.Upstream;

namespace Tdkd.Broker.Commands;

internal static class EndpointListCommand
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
            "List declared endpoints by name, origin and format",
            """
            Shows only the endpoints you declared, and whether each has a key. For the keys of built-in providers, use
            'tdkd-broker key list'.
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
        foreach (var profile in vault.SelectProfiles(profileName))
        {
            foreach (var binding in profile.Bindings)
            {
                if (binding.Endpoint is { } endpoint)
                {
                    rows.Add(
                    [
                        profile.Name, binding.Name, endpoint.Origin.ToString(), WireFormats.NameOf(endpoint.Format),
                        binding.Key is null ? "no" : "yes",
                    ]);
                }
            }
        }

        if (rows.Count == 0)
        {
            vault.Output.WriteLine("There is no declared endpoint. To add one, see 'tdkd-broker endpoint add --help'.");
            return;
        }

        TextTable.Write(vault.Output, ["PROFILE", "ENDPOINT", "ORIGIN", "FORMAT", "KEY"], rows);
    }
}
