using Tdkd.E2E.Tests.Support;
using Tdkd.TestSupport;

namespace Tdkd.E2E.Tests;

/// <summary>
/// The programs under test: the native binaries in the folder that TDKD_BIN_DIR names. These tests never build anything, so
/// they check exactly the files that would be released.
/// </summary>
public static class PublishedBinaries
{
    private const string FolderVariable = "TDKD_BIN_DIR";
    private const string ControlFolderVariable = "TDKD_CONTROL_BIN_DIR";

    public static string Client => PathOf("tdkd");

    public static string Broker => PathOf("tdkd-broker");

    /// <summary>
    /// The broker of the SecurityControl configuration, which has no process protection and is never released. A probe has
    /// to succeed against it before its failure against <see cref="Broker"/> means anything.
    /// </summary>
    public static string UnprotectedBroker => ControlPathOf("tdkd-broker");

    /// <summary>The client of that configuration, which only differs on Windows: it loads libraries as any program does.</summary>
    public static string UnprotectedClient => ControlPathOf("tdkd");

    private static string ControlPathOf(string program)
    {
        var folder = Environment.GetEnvironmentVariable(ControlFolderVariable);
        Requirements.Need(
            !string.IsNullOrEmpty(folder),
            $"Set {ControlFolderVariable} to a folder with a {program} of the SecurityControl configuration");
        return FileIn(folder!, program, ControlFolderVariable);
    }

    /// <summary>Skips the current test when no folder is given, and fails it when the folder lacks a program.</summary>
    private static string PathOf(string program)
    {
        var folder = Environment.GetEnvironmentVariable(FolderVariable);
        Assert.SkipWhen(string.IsNullOrEmpty(folder), $"Set {FolderVariable} to a folder with published binaries");
        return FileIn(folder!, program, FolderVariable);
    }

    private static string FileIn(string folder, string program, string variable)
    {
        // The tests also run from a copy outside the checkout, as a user who cannot read it; the folder is absolute then.
        var file = Path.Combine(
            Path.IsPathFullyQualified(folder) ? folder : Path.GetFullPath(folder, RepositoryRoot.PathOf()), program);
        file += OperatingSystem.IsWindows() ? ".exe" : "";
        Assert.True(File.Exists(file), $"{variable} has no {program}");
        return file;
    }
}
