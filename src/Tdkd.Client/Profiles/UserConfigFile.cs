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

        return config.LocalEndpoints.Any(endpoint => endpoint is null)
            ? throw Invalid(path, "has an empty entry in \"local_endpoints\"")
            : config;
    }

    private static ClientException Invalid(string path, string problem, Exception? cause = null) =>
        new(ExitCodes.ProfileInvalid, $"{SafeText.OneLine(path)} {problem}. Tell the user", cause);
}
