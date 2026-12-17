using Tdkd.TestSupport;

namespace Tdkd.E2E.Tests;

/// <summary>
/// The programs under test: the native binaries in the folder that TDKD_BIN_DIR names. These tests never build anything, so
/// they check exactly the files that would be released.
/// </summary>
public static class PublishedBinaries
{
    private const string FolderVariable = "TDKD_BIN_DIR";

    public static string Client => PathOf("tdkd");

    public static string Broker => PathOf("tdkd-broker");

    /// <summary>Skips the current test when no folder is given, and fails it when the folder lacks a program.</summary>
    private static string PathOf(string program)
    {
        var folder = Environment.GetEnvironmentVariable(FolderVariable);
        Assert.SkipWhen(string.IsNullOrEmpty(folder), $"Set {FolderVariable} to a folder with published binaries");

        var file = Path.Combine(Path.GetFullPath(folder!, RepositoryRoot.PathOf()), program);
        file += OperatingSystem.IsWindows() ? ".exe" : "";
        Assert.True(File.Exists(file), $"{FolderVariable} has no {program}");
        return file;
    }
}
