using System.Diagnostics;

namespace Tdkd.TestSupport;

/// <summary>
/// Keeps the tests away from the Linux login session of the person who runs them. The broker of that person listens in the
/// folder of the session, and a program without <c>XDG_RUNTIME_DIR</c> finds that folder by itself. Without this, a test
/// could lock the real broker or take its place.
/// </summary>
public static class LoginSession
{
    private const string Variable = "XDG_RUNTIME_DIR";

    private static readonly string[] SessionFolders = ["/run/user/", "/var/run/user/"];

    private static string? _original;

    /// <summary>
    /// Called before the first test of every test project. From then on this process, and every program it starts, has a
    /// folder of its own in which no broker listens.
    /// </summary>
    public static void Hide()
    {
        if (OperatingSystem.IsLinux())
        {
            _original = Environment.GetEnvironmentVariable(Variable);
            Environment.SetEnvironmentVariable(
                Variable, Path.Combine(Path.GetTempPath(), $"tdkd-tests-{Environment.ProcessId}"));
        }
    }

    /// <summary>Refuses to start a program that could reach the session.</summary>
    /// <param name="keepsSession">Gives the program the session on purpose, because it does not work without it.</param>
    /// <exception cref="InvalidOperationException">The test removed the variable or named the folder of a session.</exception>
    internal static void Guard(ProcessStartInfo start, bool keepsSession)
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        if (keepsSession)
        {
            start.Environment[Variable] = _original;
            return;
        }

        var folder = start.Environment.TryGetValue(Variable, out var value) ? value : null;
        if (folder is not ['/', ..] || SessionFolders.Any(sessions => $"{folder}/".StartsWith(sessions, StringComparison.Ordinal)))
        {
            throw new InvalidOperationException(
                $"{Variable} is '{folder}', so {start.FileName} could reach the broker of the person who runs the tests. "
                + "Name a temporary folder, or leave the variable out.");
        }
    }
}
