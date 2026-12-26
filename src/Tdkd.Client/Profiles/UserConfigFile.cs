using System.Text.Json;
using Tdkd.Contracts;
using Tdkd.Contracts.Configuration;

namespace Tdkd.Client.Profiles;

/// <summary>Reads the user's <c>config.json</c>.</summary>
internal static class UserConfigFile
{
    /// <summary>Returns the defaults when the file does not exist.</summary>
    /// <exception cref="ClientException">The file cannot be read or is invalid.</exception>
    public static UserConfig Load(string path)
    {
        UserConfig? config;
        try
        {
            config = JsonSerializer.Deserialize(File.ReadAllText(path), ContractsJsonContext.Default.UserConfig);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return new UserConfig();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw Invalid(path, "cannot be read", exception);
        }
        catch (JsonException exception)
        {
            throw Invalid(path, $"is invalid: {SafeText.OneLine(exception.Message)}", exception);
        }

        if (config is null || config.SchemaVersion != UserConfig.CurrentSchemaVersion)
        {
            throw Invalid(path, $"does not have schema_version {UserConfig.CurrentSchemaVersion}");
        }

        // The serializer accepts null items and paths of any form.
        if (config.Projects.Any(project => project is null || !Path.IsPathFullyQualified(project.Path)))
        {
            throw Invalid(path, "has an entry in \"projects\" without an absolute path");
        }

        if (config.LocalEndpoints.Any(endpoint => endpoint is null))
        {
            throw Invalid(path, "has an empty entry in \"local_endpoints\"");
        }

        return ProblemIn(config.ModelOrder) is { } problem
            ? throw Invalid(path, $"has a mistake in \"model_order\": {problem}")
            : config;
    }

    /// <summary>
    /// Finds what is wrong whatever the vault holds. An entry for a provider or a model that is not available is no mistake
    /// here: only the broker knows that, and the entry is skipped.
    /// </summary>
    private static string? ProblemIn(IReadOnlyList<ModelOrder> orders)
    {
        var profiles = new HashSet<string>(StringComparer.Ordinal);
        foreach (var order in orders)
        {
            if (order is null)
            {
                return "an entry is empty";
            }

            if (!EntryName.IsValid(order.Profile))
            {
                return $"\"{SafeText.OneLine(order.Profile)}\" is not a profile name; a name has {EntryName.Rule}";
            }

            if (!profiles.Add(order.Profile))
            {
                return $"the profile {order.Profile} has two lists";
            }

            if (order.Models.Count is < 1 or > ModelOrder.MaxModels)
            {
                return $"the list of the profile {order.Profile} has {order.Models.Count} models, but it needs 1 to "
                    + $"{ModelOrder.MaxModels}";
            }

            if (order.Models.Select(ProblemIn).FirstOrDefault(problem => problem is not null) is { } problem)
            {
                return $"in the list of the profile {order.Profile}, {problem}";
            }
        }

        return null;
    }

    private static string? ProblemIn(ModelChoice? choice) => choice switch
    {
        null => "an entry is empty",
        _ when !EntryName.IsValid(choice.Provider) =>
            $"\"{SafeText.OneLine(choice.Provider)}\" is not the name of a provider or endpoint; a name has {EntryName.Rule}",
        { Model: { } model } when !ModelId.IsValid(model) =>
            $"\"{SafeText.OneLine(model)}\" is not a model id; an id has 1 to {ModelId.MaxLength} ASCII characters without spaces",
        _ => null,
    };

    private static ClientException Invalid(string path, string problem, Exception? cause = null) =>
        new(ExitCodes.ProfileInvalid, $"{SafeText.OneLine(path)} {problem}. Tell the user", cause);
}
