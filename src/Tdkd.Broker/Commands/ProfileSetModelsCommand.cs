using System.CommandLine;
using Tdkd.Contracts;
using Tdkd.Contracts.Configuration;

namespace Tdkd.Broker.Commands;

internal static class ProfileSetModelsCommand
{
    public static Command Create(Func<CommandEnvironment> environment)
    {
        var profile = new Argument<string>("profile")
        {
            Description = "Profile that asks these models",
        };
        var entries = new Argument<string[]>("entry")
        {
            Description = "Provider or declared endpoint, or <provider>/<model>; the first one is asked first",
            Arity = ArgumentArity.ZeroOrMore,
        };
        var none = new Option<bool>("--none")
        {
            Description = "Remove the list, so that the profile uses its default provider again",
        };

        var command = new DocumentedCommand(
            "set-models",
            "Choose the models that a profile asks one after the other",
            $"""
            tdkd asks the first entry, and each of the others only when those before it gave no answer. An entry without a
            model stands for the model that the provider uses by default. A list has 1 to {ModelOrder.MaxModels} entries. One entry only
            chooses the model. Running the command again replaces the list.

            The content of a question can go to every provider in the list. Each provider has a budget of its own, so set a
            limit for each of them.

            The list is stored in config.json and counts from the next question on. It holds no secret, so no passphrase is
            asked. It is a setting of your own account, also when the broker is a service, so do not run this command as an
            administrator.

              tdkd-broker profile set-models sample-dev openrouter/sample-1 typesafe
              tdkd-broker profile set-models sample-dev --none
            """)
        {
            profile,
            entries,
            none,
        };
        command.SetAction(parsed =>
        {
            var name = ProfileBindCommand.RequireName(parsed.GetRequiredValue(profile));
            var models = Parse(parsed.GetValue(entries) ?? [], parsed.GetValue(none));
            var surroundings = environment();
            using var terminal = surroundings.OpenTerminal();

            var config = UserConfigFile.Load(surroundings.Paths.ConfigFile);
            var output = parsed.InvocationConfiguration.Output;
            if (models.Count == 0)
            {
                Remove(config, name, output);
            }
            else
            {
                config.SetModelOrder(name, models);
                Describe(name, models, output);
            }

            return ExitCodes.Success;
        });
        return command;
    }

    /// <summary>Returns an empty list for <c>--none</c>.</summary>
    /// <remarks>A refused entry is named by its place and not repeated, because it could be a key in the wrong place.</remarks>
    private static List<ModelChoice> Parse(string[] entries, bool none)
    {
        if (none == entries.Length > 0)
        {
            throw new CommandException(
                "Name the models in the order in which they are asked, or use --none to remove the list, but not both.");
        }

        if (entries.Length > ModelOrder.MaxModels)
        {
            throw new CommandException($"A list has at most {ModelOrder.MaxModels} entries.");
        }

        var models = new List<ModelChoice>();
        foreach (var entry in entries)
        {
            var place = models.Count + 1;
            var slash = entry.IndexOf('/', StringComparison.Ordinal);
            var provider = slash < 0 ? entry : entry[..slash];
            var model = slash < 0 ? null : entry[(slash + 1)..];
            if (!EntryName.IsValid(provider))
            {
                throw new CommandException(
                    $"Entry {place} does not begin with a valid name of a provider or endpoint. A name has {EntryName.Rule}. "
                    + "Write an entry as <provider> or <provider>/<model>.");
            }

            if (model is not null && !ModelId.IsValid(model))
            {
                throw new CommandException($"Entry {place} has no valid model id after the first slash. {ModelAllowCommand.ModelIdRule}");
            }

            var choice = new ModelChoice(BindingNames.Canonical(provider), model);
            if (models.IndexOf(choice) is >= 0 and var earlier)
            {
                throw new CommandException($"Entry {place} is the same provider and model as entry {earlier + 1}.");
            }

            models.Add(choice);
        }

        return models;
    }

    private static void Remove(UserConfigFile config, string profile, TextWriter output)
    {
        output.WriteLine(config.RemoveModelOrder(profile)
            ? $"Removed the list of models of {profile}, which uses its default provider again."
            : $"{profile} has no list of models, so nothing was changed.");
        output.WriteLine(ProfileBindCommand.ProfileNotChecked);
    }

    private static void Describe(string profile, List<ModelChoice> models, TextWriter output)
    {
        output.WriteLine(models.Count == 1
            ? $"{profile} now asks this model:"
            : $"{profile} now asks these models, each one only when those before it gave no answer:");
        foreach (var (index, choice) in models.Index())
        {
            var entry = choice.Model is null ? $"{choice.Provider} (its default model)" : $"{choice.Provider}/{choice.Model}";
            output.WriteLine($"  {index + 1}. {entry}");
        }

        if (models.Count == 1)
        {
            output.WriteLine("This only chooses the model. There is no fallback, because the list has no other entry.");
        }
        else
        {
            output.WriteLine("The content of a question can go to every provider in this list.");
            output.WriteLine(
                "Each provider has a budget of its own, so a limit has to be set for each of them with 'tdkd-broker budget set'.");
        }

        output.WriteLine(
            "This command does not open the vault, so it cannot tell whether that profile exists, has these providers and allows "
            + $"these models. To see problems with the list:{Environment.NewLine}  tdkd models --profile {profile}");
    }
}
