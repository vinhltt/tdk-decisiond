namespace Tdkd.Vault.Storage;

/// <summary>Files that only their owner can read and that change as a whole.</summary>
public static class PrivateFile
{
    private const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    /// <summary>
    /// Replaces a file so that a reader, or a machine that loses power, sees either the old or the new content and nothing
    /// in between. The directory has to exist, and the caller makes sure that nobody else replaces the same file.
    /// </summary>
    /// <exception cref="UnconfirmedWriteException">The file was replaced, but the system could not confirm it.</exception>
    /// <exception cref="IOException">The file could not be replaced. It still has its old content.</exception>
    /// <exception cref="UnauthorizedAccessException">The same, because the directory may not be written to.</exception>
    public static void Replace(string path, ReadOnlySpan<byte> content)
    {
        // The name is fixed, so whatever an interrupted run left behind is removed here and never piles up. It is deleted
        // and not overwritten, because its mode may be wrong.
        var temporary = path + ".tmp";
        File.Delete(temporary);
        using (var stream = new FileStream(temporary, Options(FileMode.CreateNew, FileAccess.Write)))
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

        try
        {
            DirectorySync.Flush(Path.GetDirectoryName(path)!);
        }
        catch (IOException exception)
        {
            throw new UnconfirmedWriteException(exception.Message, exception.InnerException);
        }
    }

    /// <summary>Opens a file for this process alone. A new one is readable and writable by its owner only.</summary>
    internal static FileStreamOptions Options(FileMode mode, FileAccess access)
    {
        var options = new FileStreamOptions { Mode = mode, Access = access, Share = FileShare.None, BufferSize = 0 };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = OwnerOnly;
        }

        return options;
    }
}
