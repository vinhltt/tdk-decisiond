using System.Text.Json;
using Tdkd.Contracts;

namespace Tdkd.Client.Profiles;

/// <summary>
/// <c>.agents/.tdkd.json</c>, which a project can commit to name its profile. Whoever writes to the repository controls this
/// file, so it can choose among profiles the user unlocked and can do nothing else.
/// </summary>
internal static class ProjectProfileFile
{
    private const string ProfileField = "profile";
    private const int MaxBytes = 4096;

    private static readonly string RelativePath = Path.Combine(".agents", ".tdkd.json");

    /// <summary>
    /// Looks in <paramref name="directory"/> and its parents, and not beyond the first one that has a <c>.git</c>. That entry
    /// is a file in a worktree or a submodule.
    /// </summary>
    public static string? Find(string directory)
    {
        for (var folder = new DirectoryInfo(directory); folder is not null; folder = folder.Parent)
        {
            var file = Path.Combine(folder.FullName, RelativePath);
            if (File.Exists(file))
            {
                return file;
            }

            if (Path.Exists(Path.Combine(folder.FullName, ".git")))
            {
                return null;
            }
        }

        return null;
    }

    /// <exception cref="ClientException">The file is not exactly one <c>profile</c> field with a name in it.</exception>
    public static string ReadProfile(string path)
    {
        try
        {
            using var document = JsonDocument.Parse(ReadBytes(path));
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw Invalid(path);
            }

            // Counting the properties also finds a field that appears twice.
            var fields = root.EnumerateObject().ToList();
            return fields is [{ Name: ProfileField, Value.ValueKind: JsonValueKind.String } field]
                ? ProfileName.Require(field.Value.GetString()!, SafeText.OneLine(path))
                : throw Invalid(path);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            throw Invalid(path, exception);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new ClientException(ExitCodes.ProfileInvalid, $"cannot read {SafeText.OneLine(path)}", exception);
        }
    }

    private static ReadOnlyMemory<byte> ReadBytes(string path)
    {
        using var file = File.OpenRead(path);
        var buffer = new byte[MaxBytes + 1];
        var length = file.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        if (length > MaxBytes)
        {
            throw Invalid(path);
        }

        var content = buffer.AsMemory(0, length);
        var mark = System.Text.Encoding.UTF8.Preamble;
        return content.Span.StartsWith(mark) ? content[mark.Length..] : content;
    }

    private static ClientException Invalid(string path, Exception? cause = null) => new(
        ExitCodes.ProfileInvalid,
        $$"""{{SafeText.OneLine(path)}} is invalid: it must be a JSON object with the single field "profile", such as {"profile":"sample-dev"}""",
        cause);
}
