using System.Diagnostics;

namespace Tdkd.TestSupport;

/// <summary>Deletes the folders that tests make, also when a program in them ran a moment ago.</summary>
public static class FolderDeletion
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    /// <summary>
    /// Deletes a folder and all it holds, and does nothing when it is not there. Windows keeps the file of a program in use for
    /// a moment after the program ended, so there the deletion is tried again for a while. A program that still runs after that
    /// fails the test.
    /// </summary>
    public static void Delete(string folder)
    {
        var waiting = Stopwatch.StartNew();
        while (Directory.Exists(folder))
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException
                && OperatingSystem.IsWindows()
                && waiting.Elapsed < Timeout)
            {
                Thread.Sleep(100);
            }
        }
    }
}
