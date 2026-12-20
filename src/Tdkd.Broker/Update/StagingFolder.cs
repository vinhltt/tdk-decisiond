using Tdkd.Broker.Commands;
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

    /// <summary>
    /// Windows makes the person who runs the update the owner of a new file, and every program of an owner may change who can
    /// write to it. The programs of the whole computer have to stay out of reach of those.
    /// </summary>
    private readonly bool _belongsToAdministrators;

    private StagingFolder(string path, FileStream held, bool belongsToAdministrators)
    {
        _path = path;
        _lock = held;
        _belongsToAdministrators = belongsToAdministrators;
    }

    /// <param name="requireExclusive">
    /// The rule for the install folder. A folder that is already there is used only when it passes the same rule: whoever made
    /// it may have done so while the install folder was still open to others, and keeps the right to change it.
    /// </param>
    /// <exception cref="CommandException">What is already there was not made by this update, or others can change it.</exception>
    /// <exception cref="UnauthorizedAccessException">This user may not write to the install folder.</exception>
    /// <exception cref="IOException">Another update runs, or the folder cannot be written.</exception>
    public static StagingFolder Create(string installFolder, Action<string> requireExclusive)
    {
        var path = Path.Combine(installFolder, Name);
        var belongsToAdministrators =
            OperatingSystem.IsWindows() && Environment.IsPrivilegedProcess && WriteAccess.IsOfAdministrators(installFolder);
        if (IsThere(path))
        {
            RequireOwn(path, requireExclusive);
        }
        else if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(path);
            if (belongsToAdministrators)
            {
                // Otherwise the person who runs the update owns it, and what a killed update leaves would not pass the rule above.
                WriteAccess.GiveToAdministrators(path);
            }
        }
        else
        {
            Directory.CreateDirectory(path, Private);
        }

        var lockFile = Path.Combine(path, LockName);
        RequirePlainFileOrNothing(lockFile);
        var held = new FileStream(lockFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var folder = new StagingFolder(path, held, belongsToAdministrators);

        // An update that was killed leaves its files behind.
        foreach (var leftover in Directory.EnumerateFileSystemEntries(path).Where(entry => Path.GetFileName(entry) != LockName))
        {
            if (Directory.Exists(leftover) && !IsLink(leftover))
            {
                Directory.Delete(leftover, recursive: true);
            }
            else
            {
                // Deleting a link removes the link and not what it leads to.
                File.Delete(leftover);
            }
        }

        return folder;
    }

    private static bool IsThere(string path) =>
        IsLink(path) || Directory.Exists(path) || File.Exists(path);

    private static bool IsLink(string path)
    {
        var info = new FileInfo(path);
        return info.LinkTarget is not null || (info.Exists && info.Attributes.HasFlag(FileAttributes.ReparsePoint));
    }

    private static void RequireOwn(string path, Action<string> requireExclusive)
    {
        if (IsLink(path) || !Directory.Exists(path))
        {
            throw Refusal($"{path} is {(IsLink(path) ? "a link" : "not a folder")}, and this update did not make it.", path);
        }

        try
        {
            requireExclusive(path);
        }
        catch (CommandException exception) when (exception.ExitCode == ExitCodes.UnsafeEnvironment)
        {
            throw Refusal($"{path} was there before this update, and someone else made it or can change it.", path);
        }
    }

    private static void RequirePlainFileOrNothing(string file)
    {
        if (IsLink(file) || Directory.Exists(file))
        {
            throw Refusal($"{file} is a link or a folder, and this update did not make it.", Path.GetDirectoryName(file)!);
        }
    }

    private static CommandException Refusal(string problem, string folder) => new(
        $"{problem} What is in it cannot be trusted. Nothing was changed. Find out who made it and move {folder} away, then run "
        + "the update again.",
        ExitCodes.UnsafeEnvironment);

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
        else if (_belongsToAdministrators)
        {
            WriteAccess.GiveToAdministrators(file);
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
