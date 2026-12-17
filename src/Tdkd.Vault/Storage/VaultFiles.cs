using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Tdkd.Vault.Storage;

/// <summary>The files of one vault: where they are, who may change them, and how they change without getting lost.</summary>
internal class VaultFiles
{
    /// <summary>Far above any real vault, and low enough that a file someone planted cannot exhaust the memory.</summary>
    public const int MaxFileLength = 16 * 1024 * 1024;

    private const UnixFileMode PrivateFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private const UnixFileMode PrivateDirectory = PrivateFile | UnixFileMode.UserExecute;

    private static readonly TimeSpan DefaultLockTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan LockRetryDelay = TimeSpan.FromMilliseconds(20);

    private readonly string _dataDirectory;
    private readonly string _stateDirectory;
    private readonly TimeSpan _lockTimeout;

    public VaultFiles(string dataDirectory, string stateDirectory, TimeSpan? lockTimeout = null)
    {
        _dataDirectory = Path.GetFullPath(dataDirectory);
        _stateDirectory = Path.GetFullPath(stateDirectory);
        _lockTimeout = lockTimeout ?? DefaultLockTimeout;
        VaultFile = Path.Combine(_dataDirectory, "vault.age");
        IdentityFile = Path.Combine(_dataDirectory, "identity.age");
        LockFile = Path.Combine(_dataDirectory, "vault.lock");
        GenerationFile = Path.Combine(_stateDirectory, "vault-generation");
    }

    public string VaultFile { get; }

    public string IdentityFile { get; }

    /// <summary>Empty file that exists only to be locked. It stays, because deleting a lock file is a race of its own.</summary>
    public string LockFile { get; }

    /// <summary>The highest generation seen, as a decimal number. It is no secret.</summary>
    public string GenerationFile { get; }

    /// <summary>
    /// Keeps other processes from reading or changing the files until the result is disposed. It is held only for file
    /// access, never while a key is derived.
    /// </summary>
    /// <exception cref="VaultException"><see cref="VaultError.Conflict"/> when another process does not let go.</exception>
    public IDisposable Lock()
    {
        CreatePrivateDirectory(_dataDirectory);
        var options = PrivateFileOptions(FileMode.OpenOrCreate, FileAccess.ReadWrite);
        var waiting = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                return new FileStream(LockFile, options);
            }
            catch (IOException exception) when (IsLockedByOther(exception))
            {
                if (waiting.Elapsed >= _lockTimeout)
                {
                    throw new VaultException(
                        VaultError.Conflict, "Another process is changing the vault; wait for it and try again", exception);
                }

                Thread.Sleep(LockRetryDelay);
            }
        }
    }

    /// <summary>Returns null when the file does not exist.</summary>
    /// <exception cref="VaultException"><see cref="VaultError.Corrupted"/> when the file is too large.</exception>
    public byte[]? Read(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > MaxFileLength)
            {
                throw new VaultException(VaultError.Corrupted, $"{path} is too large to be a file of this program");
            }

            var content = new byte[stream.Length];
            stream.ReadExactly(content);
            return content;
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    /// <summary>
    /// Replaces a file so that a reader, or a machine that loses power, sees either the old or the new content and nothing
    /// in between. The caller holds the lock.
    /// </summary>
    public virtual void Replace(string path, ReadOnlySpan<byte> content)
    {
        var directory = Path.GetDirectoryName(path)!;
        CreatePrivateDirectory(directory);

        // The name is fixed, so whatever an interrupted run left behind is removed here and never piles up. It is deleted
        // and not overwritten, because its mode may be wrong.
        var temporary = path + ".tmp";
        File.Delete(temporary);
        using (var stream = new FileStream(temporary, PrivateFileOptions(FileMode.CreateNew, FileAccess.Write)))
        {
            stream.Write(content);
            stream.Flush(flushToDisk: true);
        }

        // On NTFS only the replace operation is atomic, and it needs a file to replace.
        if (OperatingSystem.IsWindows() && File.Exists(path))
        {
            File.Replace(temporary, path, destinationBackupFileName: null);
        }
        else
        {
            File.Move(temporary, path, overwrite: true);
        }

        DirectorySync.Flush(directory);
    }

    /// <summary>Returns zero when no generation was recorded yet.</summary>
    /// <exception cref="VaultException"><see cref="VaultError.Corrupted"/>.</exception>
    public long ReadHighestGeneration()
    {
        if (Read(GenerationFile) is not { } content)
        {
            return 0;
        }

        return long.TryParse(content.AsSpan().TrimEnd((byte)'\n'), NumberStyles.None, CultureInfo.InvariantCulture, out var generation)
            ? generation
            : throw new VaultException(
                VaultError.Corrupted, $"{GenerationFile} is damaged; delete it if you trust the vault as it is now");
    }

    public void WriteHighestGeneration(long generation) =>
        Replace(GenerationFile, Encoding.ASCII.GetBytes(string.Create(CultureInfo.InvariantCulture, $"{generation}\n")));

    private static FileStreamOptions PrivateFileOptions(FileMode mode, FileAccess access)
    {
        var options = new FileStreamOptions { Mode = mode, Access = access, Share = FileShare.None, BufferSize = 0 };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = PrivateFile;
        }

        return options;
    }

    /// <summary>On Windows the folders of the user profile are private already, and a service sets its own access list.</summary>
    private static void CreatePrivateDirectory(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(path);
            return;
        }

        Directory.CreateDirectory(path, PrivateDirectory);
        if (File.GetUnixFileMode(path) != PrivateDirectory)
        {
            File.SetUnixFileMode(path, PrivateDirectory);
        }
    }

    private static bool IsLockedByOther(IOException exception)
    {
        const int sharingViolation = unchecked((int)0x80070020); // ERROR_SHARING_VIOLATION
        const int wouldBlockLinux = 11; // EWOULDBLOCK
        const int wouldBlockMac = 35;
        var expected = OperatingSystem.IsWindows() ? sharingViolation
            : OperatingSystem.IsMacOS() ? wouldBlockMac
            : wouldBlockLinux;
        return exception.HResult == expected;
    }
}
