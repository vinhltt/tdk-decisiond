namespace Tdkd.Contracts.Configuration;

public enum OsFamily
{
    Linux,
    MacOS,
    Windows,
}

/// <summary>The facts about the current user that decide where files and sockets live.</summary>
/// <param name="Variable">Looks up an environment variable; returns null when it is not set.</param>
public sealed record UserEnvironment(OsFamily Os, string Home, string UserName, Func<string, string?> Variable)
{
    public static UserEnvironment Current { get; } = new(
        OperatingSystem.IsWindows() ? OsFamily.Windows : OperatingSystem.IsMacOS() ? OsFamily.MacOS : OsFamily.Linux,
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        Environment.UserName,
        Environment.GetEnvironmentVariable);
}
