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
        string? repeated;
        try
        {
            var text = File.ReadAllText(path);
            config = JsonSerializer.Deserialize(text, ContractsJsonContext.Default.UserConfig);
            repeated = config is null ? null : FindRepeatedLimit(text);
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
        catch (InvalidOperationException exception)
        {
            // A name or text with half a surrogate pair is valid JSON, and this is noticed only when it is read.
            throw Invalid(path, "is invalid: it holds a text that is not valid Unicode", exception);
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

        if (ProblemIn(config.ModelOrder) is { } problem)
        {
            throw Invalid(path, $"has a mistake in \"model_order\": {problem}");
        }

        if (repeated is not null)
        {
            throw Invalid(
                path,
                $"has a mistake in \"{SafeText.OneLine(repeated)}\": the name appears twice, so nobody can tell which one counts");
        }

        return (ProblemIn("rate_limits", config.RateLimits) ?? ProblemIn("providers", config.Providers) ?? ProblemIn(config.Profiles))
            is var (place, mistake)
            ? throw Invalid(path, $"has a mistake in \"{place}\": {mistake}")
            : config;
    }

    /// <summary>Finds a name that appears twice in the parts with limits. The serializer silently takes the last one.</summary>
    /// <returns>The names that lead to it, or null.</returns>
    private static string? FindRepeatedLimit(string text)
    {
        using var document = JsonDocument.Parse(text);
        foreach (var part in (string[])["rate_limits", "providers", "profiles"])
        {
            var found = document.RootElement.EnumerateObject().Where(field => field.NameEquals(part)).ToList();
            if (found.Count > 1)
            {
                return part;
            }

            if (found is [var only] && FindRepeatedName(only.Value, part) is { } place)
            {
                return place;
            }
        }

        return null;
    }

    private static string? FindRepeatedName(JsonElement value, string place)
    {
        if (value.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in value.EnumerateObject())
        {
            var inner = $"{place}.{field.Name}";
            if (!names.Add(field.Name))
            {
                return inner;
            }

            if (FindRepeatedName(field.Value, inner) is { } repeated)
            {
                return repeated;
            }
        }

        return null;
    }

    private static (string Place, string Problem)? ProblemIn(string place, RateLimits limits) => limits switch
    {
        { MaxParallel: < 1 or > RateLimits.LargestMaxParallel } =>
            (place, $"max_parallel is {limits.MaxParallel}, but it needs 1 to {RateLimits.LargestMaxParallel}"),
        { RequestsPerMinute: < 0 or > RateLimits.LargestRequestsPerMinute } => (
            place,
            $"requests_per_minute is {limits.RequestsPerMinute}, but it needs 0 to {RateLimits.LargestRequestsPerMinute}, where 0 "
            + "stands for no limit"),
        _ => null,
    };

    private static (string Place, string Problem)? ProblemIn(string place, IReadOnlyDictionary<string, ProviderSettings> providers)
    {
        foreach (var (name, settings) in providers)
        {
            if (!EntryName.IsValid(name))
            {
                return (place, $"\"{SafeText.OneLine(name)}\" is not the name of a provider or endpoint; a name has {EntryName.Rule}");
            }

            // The serializer accepts null here.
            if (settings is null)
            {
                return (place, $"the entry {name} is empty");
            }

            if (ProblemIn($"{place}.{name}.rate_limits", settings.RateLimits) is { } problem)
            {
                return problem;
            }
        }

        return null;
    }

    private static (string Place, string Problem)? ProblemIn(IReadOnlyDictionary<string, ProfileSettings> profiles)
    {
        const string Place = "profiles";
        foreach (var (name, settings) in profiles)
        {
            if (!EntryName.IsValid(name))
            {
                return (Place, $"\"{SafeText.OneLine(name)}\" is not a profile name; a name has {EntryName.Rule}");
            }

            if (settings is null)
            {
                return (Place, $"the entry {name} is empty");
            }

            if (ProblemIn($"{Place}.{name}.providers", settings.Providers) is { } problem)
            {
                return problem;
            }
        }

        return null;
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
