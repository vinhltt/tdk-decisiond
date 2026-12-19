namespace Tdkd.Contracts.Configuration;

/// <summary>Per-user locations shared by the client and a broker that runs as the same user.</summary>
/// <param name="ConfigFile">Plain settings without secrets; see <see cref="UserConfig"/>.</param>
/// <param name="DataDirectory">Encrypted vault files. Only the broker reads them.</param>
/// <param name="StateDirectory">Highest vault generation seen, audit log, update-check cache.</param>
/// <param name="RuntimeDirectory">Holds the broker socket; created with mode 0700.</param>
public sealed record TdkdPaths(string ConfigFile, string DataDirectory, string StateDirectory, string RuntimeDirectory)
{
    private const string AppName = "tdkd";

    public static TdkdPaths For(UserEnvironment user) => user.Os switch
    {
        OsFamily.Windows => InOneFolder(
            $@"{AbsoluteOrDefault(user, "LOCALAPPDATA", $@"{user.Home}\AppData\Local")}\{AppName}", '\\'),
        OsFamily.MacOS => InOneFolder($"{user.Home}/Library/Application Support/{AppName}", '/'),
        _ => ForXdg(user),
    };

    private static TdkdPaths InOneFolder(string root, char separator) =>
        new($"{root}{separator}config.json", root, $"{root}{separator}state", $"{root}{separator}run");

    private static TdkdPaths ForXdg(UserEnvironment user)
    {
        var config = AbsoluteOrDefault(user, "XDG_CONFIG_HOME", $"{user.Home}/.config");
        var data = AbsoluteOrDefault(user, "XDG_DATA_HOME", $"{user.Home}/.local/share");
        var state = AbsoluteOrDefault(user, "XDG_STATE_HOME", $"{user.Home}/.local/state");

        // Without the folder of a login session, a folder only this user can write beats a predictable name in /tmp.
        var runtime = AbsoluteOrDefault(user, "XDG_RUNTIME_DIR", user.SessionDirectory) is { } session
            ? $"{session}/{AppName}"
            : $"{state}/{AppName}/run";

        return new($"{config}/{AppName}/config.json", $"{data}/{AppName}", $"{state}/{AppName}", runtime);
    }

    /// <summary>The XDG specification says a relative path in one of its variables must be ignored.</summary>
    private static string? AbsoluteOrDefault(UserEnvironment user, string variable, string? fallback)
    {
        var value = user.Variable(variable);
        var isAbsolute = user.Os == OsFamily.Windows
            ? value is { Length: > 2 } && value[1] == ':'
            : value is { Length: > 0 } && value[0] == '/';
        return isAbsolute ? value!.TrimEnd('/', '\\') : fallback;
    }
}
