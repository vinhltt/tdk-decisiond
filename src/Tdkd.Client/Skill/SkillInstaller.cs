using Tdkd.Contracts;

namespace Tdkd.Client.Skill;

/// <param name="Written">Files that were created or replaced, relative to the skill folder.</param>
/// <param name="Unchanged">Files that already had the content of this version.</param>
internal sealed record SkillInstallResult(IReadOnlyList<string> Written, IReadOnlyList<string> Unchanged);

/// <summary>Writes the embedded skill into the folder where an agent looks for skills.</summary>
internal static class SkillInstaller
{
    private const string SkillFolder = "tdkd";

    /// <summary>
    /// The folder of the skill. Claude Code reads <c>.claude/skills</c>. Codex and the other agents that follow the shared
    /// convention read <c>.agents/skills</c>; Codex has no folder of its own, so both names lead to the same place.
    /// </summary>
    /// <param name="baseDirectory">The project folder, or the home folder of the user.</param>
    public static string FolderFor(string agent, string baseDirectory) => agent switch
    {
        "claude" => Path.Combine(baseDirectory, ".claude", "skills", SkillFolder),
        "codex" or "agents" => Path.Combine(baseDirectory, ".agents", "skills", SkillFolder),
        _ => throw new ArgumentException($"Unknown agent {agent}", nameof(agent)),
    };

    /// <summary>
    /// Writes every file, or none when a file differs from this version's file and <paramref name="force"/> is not set. Such a
    /// file was edited by hand or comes from another version of the skill; the two cannot be told apart, and neither is
    /// overwritten silently.
    /// </summary>
    /// <exception cref="ClientException">A file is kept, a link points out of the folder, or the disk refuses a write.</exception>
    public static SkillInstallResult Install(string folder, bool force)
    {
        try
        {
            return InstallFiles(folder, force);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new ClientException(
                ExitCodes.InvalidUsage,
                $"cannot write the skill into {SafeText.OneLine(folder)}: {SafeText.OneLine(exception.Message)}",
                exception);
        }
    }

    private static SkillInstallResult InstallFiles(string folder, bool force)
    {
        // A link here would send the writes to wherever it points. The folders above the skill folder may be links, because
        // some users keep their agent settings in another repository and link to them.
        foreach (var directory in EmbeddedSkill.Files.Select(file => Path.GetDirectoryName(PathOf(folder, file))!).Distinct())
        {
            if (IsLink(directory))
            {
                throw new ClientException(
                    ExitCodes.InvalidUsage,
                    $"{SafeText.OneLine(directory)} is a link, so the skill would be written somewhere else. Remove the link first");
            }
        }

        var toWrite = new List<string>();
        var kept = new List<string>();
        var unchanged = new List<string>();
        foreach (var file in EmbeddedSkill.Files)
        {
            switch (Compare(PathOf(folder, file), EmbeddedSkill.ReadAll(file)))
            {
                case FileState.Same:
                    unchanged.Add(file);
                    break;
                case FileState.Missing:
                    toWrite.Add(file);
                    break;
                default:
                    (force ? toWrite : kept).Add(file);
                    break;
            }
        }

        if (kept.Count > 0)
        {
            throw new ClientException(
                ExitCodes.InvalidUsage,
                $"nothing was written, because {SafeText.OneLine(string.Join(", ", kept))} in {SafeText.OneLine(folder)} "
                + (kept.Count == 1 ? "is" : "are")
                + " not the same as this version's file: edited by hand, written by another version of tdkd, or a link. "
                + "Run the command again with --force to replace them");
        }

        foreach (var file in toWrite)
        {
            WriteAtomically(PathOf(folder, file), EmbeddedSkill.ReadAll(file));
        }

        return new SkillInstallResult(toWrite, unchanged);
    }

    private enum FileState
    {
        Missing,
        Same,
        Different,
    }

    private static FileState Compare(string path, byte[] content)
    {
        // A link is never read: its target may be a file of someone else. With --force the link itself is replaced.
        if (IsLink(path))
        {
            return FileState.Different;
        }

        if (Directory.Exists(path))
        {
            throw new IOException($"{path} is a folder");
        }

        return !File.Exists(path)
            ? FileState.Missing
            : File.ReadAllBytes(path).AsSpan().SequenceEqual(content) ? FileState.Same : FileState.Different;
    }

    /// <summary>Reports a link even when its target does not exist, which <c>File.Exists</c> cannot tell.</summary>
    private static bool IsLink(string path)
    {
        try
        {
            return File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
    }

    private static void WriteAtomically(string path, byte[] content)
    {
        var directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(content);
                stream.Flush(flushToDisk: true);
            }

            // Replaces a file or a link by name; the target of a link is left alone.
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
    }

    private static string PathOf(string folder, string file) =>
        Path.Combine(folder, file.Replace('/', Path.DirectorySeparatorChar));
}
