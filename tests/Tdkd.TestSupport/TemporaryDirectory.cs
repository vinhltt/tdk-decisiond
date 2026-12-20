using System.Diagnostics;
using System.Runtime.Versioning;

namespace Tdkd.TestSupport;

/// <summary>A directory only this user can read, deleted at the end of the test.</summary>
public sealed class TemporaryDirectory : IDisposable
{
    private static readonly TimeSpan DeletionTimeout = TimeSpan.FromSeconds(10);

    public string Root { get; } = OperatingSystem.IsMacOS()
        ? CreateWithShortPath()
        : Directory.CreateTempSubdirectory("tdkd-test-").FullName;

    public string PathOf(params string[] parts) => Path.Combine([Root, .. parts]);

    /// <summary>
    /// macOS allows 103 bytes for the path of a Unix socket, and the folder it gives each user for temporary files takes up
    /// half of that. Not <c>/tmp</c>, because that is a link and some tests compare paths.
    /// </summary>
    [SupportedOSPlatform("macos")]
    private static string CreateWithShortPath() => Directory.CreateDirectory(
        $"/private/tmp/tdkd-test-{Path.GetRandomFileName()}",
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute).FullName;

    /// <summary>
    /// Windows keeps the file of a program in use for a moment after the program ended, so there the deletion is tried again
    /// for a while. A program that still runs after that fails the test.
    /// </summary>
    public void Dispose()
    {
        var waiting = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                Directory.Delete(Root, recursive: true);
                return;
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException
                && OperatingSystem.IsWindows()
                && waiting.Elapsed < DeletionTimeout)
            {
                Thread.Sleep(100);
            }
        }
    }
}
