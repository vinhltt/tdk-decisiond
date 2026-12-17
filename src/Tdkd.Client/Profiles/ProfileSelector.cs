using Tdkd.Contracts.Configuration;

namespace Tdkd.Client.Profiles;

/// <summary>Finds the profile for a command. The most specific source that names one wins.</summary>
/// <remarks>The choice is a convenience, not a boundary: every unlocked profile can be reached by naming it.</remarks>
internal sealed class ProfileSelector(UserEnvironment user, UserConfig config)
{
    public const string Variable = "TDKD_PROFILE";

    /// <param name="option">Value of <c>--profile</c>; null when it was not given.</param>
    /// <returns>The profile, or null when no source names one.</returns>
    /// <exception cref="ClientException">The winning source holds no valid name. A weaker source never replaces it.</exception>
    public SelectedProfile? Select(string? option, string directory)
    {
        if (option is not null)
        {
            return Selected(option, "--profile");
        }

        if (user.Variable(Variable) is { Length: > 0 } variable)
        {
            return Selected(variable, Variable);
        }

        if (FindMapping(directory) is { } mapping)
        {
            return Selected(mapping.Profile, $"the mapping of {SafeText.OneLine(mapping.Path)} in config.json");
        }

        if (ProjectProfileFile.Find(directory) is { } file)
        {
            return new SelectedProfile(ProjectProfileFile.ReadProfile(file), SafeText.OneLine(file));
        }

        return config.DefaultProfile is { } fallback ? Selected(fallback, "default_profile in config.json") : null;
    }

    private static SelectedProfile Selected(string name, string source) => new(ProfileName.Require(name, source), source);

    private ProjectMapping? FindMapping(string directory)
    {
        var current = DirectoryPaths.Resolve(directory);
        return config.Projects
            .Select(mapping => (Mapping: mapping, Path: DirectoryPaths.Resolve(mapping.Path)))
            .Where(candidate => DirectoryPaths.Contains(candidate.Path, current, user.Os))
            .OrderByDescending(candidate => candidate.Path.Length)
            .FirstOrDefault()
            .Mapping;
    }
}
