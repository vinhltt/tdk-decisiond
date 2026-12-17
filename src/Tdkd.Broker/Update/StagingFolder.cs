using Tdkd.Contracts;

namespace Tdkd.Broker.Update;

/// <summary>
/// A folder inside an install folder, so that a checked program can be renamed into place, and proof that this user may
/// change the install folder. Only one update at a time can have it. It disappears with everything in it.
/// </summary>
internal sealed class StagingFolder : IDisposable
{
    private const string Name = ".tdkd-update";
    private const string LockName = "lock";
    private const UnixFileMode Private = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private const UnixFileMode Program = Private | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
        | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;

    private readonly string _path;
    private readonly FileStream _lock;

    private StagingFolder(string path, FileStream held)
    {
        _path = path;
        _lock = held;
    }

    /// <exception cref="UnauthorizedAccessException">This user may not write to the install folder.</exception>
    /// <exception cref="IOException">Another update runs, or the folder cannot be written.</exception>
    public static StagingFolder Create(string installFolder)
    {
        var path = Path.Combine(installFolder, Name);
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(path);
        }
        else
        {
            Directory.CreateDirectory(path, Private);
        }

        var held = new FileStream(Path.Combine(path, LockName), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var folder = new StagingFolder(path, held);

        // An update that was killed leaves its files behind.
        foreach (var leftover in Directory.EnumerateFiles(path).Where(file => Path.GetFileName(file) != LockName))
        {
            File.Delete(leftover);
        }

        return folder;
    }

    /// <summary>Writes an executable file and returns its path.</summary>
    /// <exception cref="IOException">The file cannot be written.</exception>
    public string Add(string name, byte[] content)
    {
        var file = Path.Combine(_path, name);
        using (var stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write))
        {
            stream.Write(content);
            stream.Flush(flushToDisk: true);
        }

        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(file, Program);
        }

        return file;
    }

    public void Dispose()
    {
        _lock.Dispose();
        try
        {
            Directory.Delete(_path, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A leftover is harmless: nothing starts programs from it, and the next update empties it.
        }
    }
}
