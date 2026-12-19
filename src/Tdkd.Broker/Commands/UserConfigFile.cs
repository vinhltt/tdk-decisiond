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
            if (root is null || config is null || config.Projects.Any(project => project is null))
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
