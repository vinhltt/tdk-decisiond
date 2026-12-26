using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Tdkd.Contracts;
using Tdkd.Contracts.Configuration;

namespace Tdkd.Broker.Commands;

/// <summary>
/// Changes the user's <c>config.json</c>. It edits the JSON itself, so that a field this version does not know survives.
/// </summary>
/// <remarks>Agents can edit this file too. What it holds is shown only after a check or through <see cref="VisibleText"/>.</remarks>
internal sealed class UserConfigFile
{
    private static readonly JsonDocumentOptions ReadOptions = new() { AllowDuplicateProperties = false };

    // Keeps a path with accents readable. The file is never part of a web page, which is what the stricter default is for.
    private static readonly JsonWriterOptions WriteOptions =
        new() { Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly string _path;
    private readonly JsonObject _root;
    private UserConfig _config;

    private UserConfigFile(string path, JsonObject root, UserConfig config)
    {
        _path = path;
        _root = root;
        _config = config;
    }

    public string? DefaultProfile => _config.DefaultProfile;

    public IReadOnlyList<ProjectMapping> Projects => _config.Projects;

    public IReadOnlyList<ModelOrder> ModelOrders => _config.ModelOrder;

    public IReadOnlyDictionary<string, ProfileSettings> Profiles => _config.Profiles;

    /// <summary>Returns the defaults when the file does not exist; the first change creates it.</summary>
    /// <exception cref="CommandException">The file is damaged. It is never overwritten in that state.</exception>
    public static UserConfigFile Load(string path)
    {
        byte[] content;
        try
        {
            content = File.ReadAllBytes(path);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return new UserConfigFile(
                path, new JsonObject { [NameOf(nameof(UserConfig.SchemaVersion))] = UserConfig.CurrentSchemaVersion }, new UserConfig());
        }

        try
        {
            var root = JsonNode.Parse(content, documentOptions: ReadOptions) as JsonObject;
            var config = root.Deserialize(ContractsJsonContext.Default.UserConfig);
            if (root is null || config is null || config.Projects.Any(project => project is null)
                || config.ModelOrder.Any(order => order is null || order.Models.Any(choice => choice is null))
                || HasEmptyEntry(config.Providers)
                || config.Profiles.Values.Any(profile => profile is null || HasEmptyEntry(profile.Providers)))
            {
                throw Damaged(path, "does not hold the settings of this program");
            }

            return config.SchemaVersion == UserConfig.CurrentSchemaVersion
                ? new UserConfigFile(path, root, config)
                : throw Damaged(path, "was written by another version of this program");
        }
        catch (JsonException exception)
        {
            throw Damaged(path, exception.LineNumber is { } line ? $"is not valid near line {line + 1}" : "is not valid");
        }
        catch (InvalidOperationException)
        {
            // A name or text with half a surrogate pair is valid JSON, and this is noticed only when it is read.
            throw Damaged(path, "is not valid");
        }
    }

    /// <param name="profile">Null leaves no default.</param>
    public void SetDefaultProfile(string? profile)
    {
        var field = NameOf(nameof(UserConfig.DefaultProfile));
        if (profile is null)
        {
            _root.Remove(field);
        }
        else
        {
            _root[field] = profile;
        }

        Save();
    }

    /// <summary>Makes a directory use a profile. Replaces an earlier entry for the same directory.</summary>
    /// <param name="directory">Absolute and normalized.</param>
    public void MapProject(string directory, string profile)
    {
        var field = NameOf(nameof(UserConfig.Projects));
        var pathField = NameOf(nameof(ProjectMapping.Path));
        if (_root[field] is not JsonArray projects)
        {
            _root[field] = projects = [];
        }

        var entry = projects.OfType<JsonObject>().FirstOrDefault(known => (string?)known[pathField] == directory);
        if (entry is null)
        {
            entry = new JsonObject { [pathField] = directory };
            projects.Add((JsonNode)entry);
        }

        entry[NameOf(nameof(ProjectMapping.Profile))] = profile;
        Save();
    }

    /// <summary>Makes a profile ask these models. Replaces its earlier list and leaves those of other profiles alone.</summary>
    /// <param name="models">1 to <see cref="ModelOrder.MaxModels"/> choices, the first one first.</param>
    public void SetModelOrder(string profile, IReadOnlyList<ModelChoice> models)
    {
        var field = NameOf(nameof(UserConfig.ModelOrder));
        if (_root[field] is not JsonArray orders)
        {
            _root[field] = orders = [];
        }

        var known = OrdersOf(orders, profile);
        var order = known.FirstOrDefault();
        if (order is null)
        {
            order = new JsonObject { [NameOf(nameof(ModelOrder.Profile))] = profile };
            orders.Add((JsonNode)order);
        }

        // A profile has one list. A file that somebody edited can hold more, and then nobody could tell which one counts.
        foreach (var other in known.Skip(1))
        {
            orders.Remove(other);
        }

        order[NameOf(nameof(ModelOrder.Models))] = new JsonArray([.. models.Select(ToJson)]);
        Save();
    }

    /// <returns>False when the profile had no list; the file stays as it is then.</returns>
    public bool RemoveModelOrder(string profile)
    {
        var field = NameOf(nameof(UserConfig.ModelOrder));
        if (_root[field] is not JsonArray orders || OrdersOf(orders, profile) is not { Count: > 0 } known)
        {
            return false;
        }

        known.ForEach(order => orders.Remove(order));
        if (orders.Count == 0)
        {
            _root.Remove(field);
        }

        Save();
        return true;
    }

    /// <summary>Limits how fast a batch may ask. Changes one level and leaves the others alone.</summary>
    /// <param name="profile">Null for a level that counts in every profile.</param>
    /// <param name="provider">Null, together with the profile, for the level that counts for every provider.</param>
    /// <param name="limits">A number that is null stays as it is.</param>
    /// <returns>Both numbers of the level after the change.</returns>
    public RateLimits SetRateLimits(string? profile, string? provider, RateLimits limits)
    {
        var level = _root;
        foreach (var name in PathTo(profile, provider))
        {
            if (level[name] is not JsonObject next)
            {
                level[name] = next = [];
            }

            level = next;
        }

        Set(nameof(RateLimits.MaxParallel), limits.MaxParallel);
        Set(nameof(RateLimits.RequestsPerMinute), limits.RequestsPerMinute);
        Save();
        return level.Deserialize(ContractsJsonContext.Default.RateLimits)!;

        void Set(string property, int? value)
        {
            if (value is { } number)
            {
                level[NameOf(property)] = number;
            }
        }
    }

    /// <summary>
    /// Removes the limits of one level, and every object around them that is empty then. A person can have written the file, so the
    /// provider is removed in every spelling.
    /// </summary>
    /// <returns>False when the level had no limits; the file stays as it is then.</returns>
    public bool RemoveRateLimits(string? profile, string? provider)
    {
        var providers = profile is null ? _config.Providers : _config.Profiles.GetValueOrDefault(profile)?.Providers;
        List<string?> spellings = provider is null
            ? [null]
            : [.. providers?.Keys.Where(name => BindingNames.Canonical(name) == provider) ?? []];
        return SaveIf(spellings.Count(spelling => Remove(PathTo(profile, spelling))) > 0);
    }

    /// <summary>Removes everything that counts for one profile alone, apart from its list of models.</summary>
    /// <returns>False when there was nothing; the file stays as it is then.</returns>
    public bool RemoveProfileSettings(string profile) => SaveIf(Remove([NameOf(nameof(UserConfig.Profiles)), profile]));

    private static bool HasEmptyEntry(IReadOnlyDictionary<string, ProviderSettings> providers) =>
        providers.Values.Any(provider => provider is null);

    /// <summary>The names of the objects around the limits of a level, from the outside to the inside.</summary>
    private static List<string> PathTo(string? profile, string? provider)
    {
        List<string> path = [];
        if (profile is not null)
        {
            path.AddRange([NameOf(nameof(UserConfig.Profiles)), profile]);
        }

        if (provider is not null)
        {
            path.AddRange([NameOf(nameof(UserConfig.Providers)), provider]);
        }

        path.Add(NameOf(nameof(UserConfig.RateLimits)));
        return path;
    }

    private bool SaveIf(bool isChanged)
    {
        if (isChanged)
        {
            Save();
        }

        return isChanged;
    }

    /// <summary>Removes what the path leads to, and every object around it that is empty then. The caller saves.</summary>
    private bool Remove(IReadOnlyList<string> path)
    {
        List<JsonObject> around = [_root];
        foreach (var name in path.SkipLast(1))
        {
            if (around[^1][name] is not JsonObject next)
            {
                return false;
            }

            around.Add(next);
        }

        if (!around[^1].Remove(path[^1]))
        {
            return false;
        }

        for (var depth = path.Count - 1; depth > 0 && around[depth].Count == 0; depth--)
        {
            around[depth - 1].Remove(path[depth - 1]);
        }

        return true;
    }

    private static List<JsonObject> OrdersOf(JsonArray orders, string profile) =>
        [.. orders.OfType<JsonObject>().Where(order => (string?)order[NameOf(nameof(ModelOrder.Profile))] == profile)];

    private static JsonNode ToJson(ModelChoice choice)
    {
        var node = new JsonObject { [NameOf(nameof(ModelChoice.Provider))] = choice.Provider };
        if (choice.Model is not null)
        {
            node[NameOf(nameof(ModelChoice.Model))] = choice.Model;
        }

        return node;
    }

    private static string NameOf(string property) => JsonNamingPolicy.SnakeCaseLower.ConvertName(property);

    private static CommandException Damaged(string path, string problem) => new(
        $"{path} {problem}, so it was left as it is. Correct it, or move it away to start with a new one. Then run the "
        + "command again.",
        ExitCodes.InternalError);

    private void Save()
    {
        using var content = new MemoryStream();
        using (var writer = new Utf8JsonWriter(content, WriteOptions))
        {
            _root.WriteTo(writer);
        }

        content.WriteByte((byte)'\n');
        Replace(content.ToArray());
        _config = _root.Deserialize(ContractsJsonContext.Default.UserConfig)!;
    }

    /// <summary>A reader, or a machine that loses power, sees the old content or the new one and nothing in between.</summary>
    private void Replace(byte[] content)
    {
        // People keep their settings in a repository and link to them. The link stays, and the file behind it changes.
        var file = new FileInfo(_path).LinkTarget is null
            ? _path
            : File.ResolveLinkTarget(_path, returnFinalTarget: true)!.FullName;
        CreateFolder(Path.GetDirectoryName(file)!);

        var temporary = file + ".tmp";
        File.Delete(temporary); // Left behind by an interrupted run.
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = File.Exists(file)
                ? File.GetUnixFileMode(file)
                : UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        using (var stream = new FileStream(temporary, options))
        {
            stream.Write(content);
            stream.Flush(flushToDisk: true);
        }

        File.Move(temporary, file, overwrite: true);
    }

    /// <summary>Nobody else needs to look into a new folder. One that exists is the user's choice and stays as it is.</summary>
    private static void CreateFolder(string folder)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(folder); // Private already, as part of the user profile.
        }
        else
        {
            Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }
}
