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
        // Without this option, a home directory that does not exist yet becomes an empty text, and every path derived from it
        // would start at the root of the file system.
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile, Environment.SpecialFolderOption.DoNotVerify),
        Environment.UserName,
        Environment.GetEnvironmentVariable)
    {
        SessionDirectory = OperatingSystem.IsLinux() ? Configuration.SessionDirectory.Find() : null,
    };

    /// <summary>
    /// The private folder of the login session on Linux, as the system has it. It counts only when <c>XDG_RUNTIME_DIR</c> does
    /// not name one; null when there is none.
    /// </summary>
    public string? SessionDirectory { get; init; }
}
