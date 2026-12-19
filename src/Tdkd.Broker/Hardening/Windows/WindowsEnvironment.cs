using System.Runtime.Versioning;

namespace Tdkd.Broker.Hardening.Windows;

/// <summary>
/// The environment of the broker on Windows. The launcher builds it from nothing, because the .NET runtime obeys variables
/// with the prefix <c>DOTNET_</c> before any code of this program runs.
/// </summary>
internal static class WindowsEnvironment
{
    /// <summary>
    /// Taken over from the user: where the files are, and who the user is. They point the broker at files and choose no code.
    /// </summary>
    private static readonly string[] TakenOver = ["USERPROFILE", "LOCALAPPDATA", "TEMP", "TMP", "USERNAME", "USERDOMAIN"];

    /// <summary>
    /// Asked from the system and not taken over. Windows expands this variable to find the libraries of its network code, so
    /// whoever sets it would choose them.
    /// </summary>
    private const string SystemFolder = "SystemRoot";

    private const string SystemDrive = "SystemDrive";

    /// <summary>Names on Windows are the same whatever the case of their letters.</summary>
    private static readonly HashSet<string> AllowedNames =
        new([.. TakenOver, SystemFolder, SystemDrive], StringComparer.OrdinalIgnoreCase);

    /// <param name="read">Returns the value of a variable of the launcher, or null.</param>
    [SupportedOSPlatform("windows")]
    public static Dictionary<string, string> Build(Func<string, string?> read)
    {
        var folder = Path.GetDirectoryName(Environment.SystemDirectory)!;
        var variables = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [SystemFolder] = folder,
            [SystemDrive] = Path.GetPathRoot(folder)!.TrimEnd('\\'),
        };
        foreach (var name in TakenOver)
        {
            if (read(name) is { Length: > 0 } value)
            {
                variables[name] = value;
            }
        }

        return variables;
    }

    /// <summary>Returns the names that are neither on the list nor in <paramref name="keyVariables"/>.</summary>
    public static IReadOnlyList<string> UnexpectedNames(IEnumerable<string> names, IReadOnlyCollection<string> keyVariables) =>
        [.. names.Where(name => !AllowedNames.Contains(name) && !keyVariables.Contains(name, StringComparer.OrdinalIgnoreCase))];
}
