using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Tdkd.Broker.Commands;
using Tdkd.Contracts;
using Tdkd.Contracts.Release;

namespace Tdkd.Broker.Update;

/// <param name="Asset">Name of the file in a release.</param>
/// <param name="FileName">Name of the installed program.</param>
internal sealed record ReleaseProgram(string Asset, string FileName);

/// <param name="NewFile">A checked program in the same file system as <paramref name="Target"/>.</param>
internal sealed record Replacement(string NewFile, string Target);

/// <summary>The two programs on disk: their names, the version they print, and how they are replaced.</summary>
internal static class ProgramFiles
{
    // The first start of a new program can wait for a malware scan.
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(60);

    /// <summary>The platform part of the release files for this process, or null when there is no release for it.</summary>
    public static string? CurrentPlatform()
    {
        var system = OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsMacOS() ? "osx" : "linux";
        var platform = $"{system}-{RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant()}";
        return ReleaseAssets.Platforms.Contains(platform) ? platform : null;
    }

    public static ReleaseProgram Client(string platform) => new(ReleaseAssets.ClientBinary(platform), FileName("tdkd", platform));

    public static ReleaseProgram Broker(string platform) =>
        new(ReleaseAssets.BrokerBinary(platform), FileName("tdkd-broker", platform));

    /// <summary>Returns the version a program prints, or null when it does not run or does not end in time.</summary>
    public static async Task<string?> ReadVersionAsync(string program, CancellationToken cancellationToken)
    {
        Process process;
        try
        {
            process = Process.Start(new ProcessStartInfo(program, ["--version"])
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
            })!;
        }
        catch (Win32Exception)
        {
            return null;
        }

        using (process)
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            timeout.CancelAfter(StartTimeout);
            try
            {
                var output = await process.StandardOutput.ReadToEndAsync(timeout.Token);
                await process.WaitForExitAsync(timeout.Token);
                return process.ExitCode == 0 ? output.TrimEnd('\r', '\n') : null;
            }
            catch (OperationCanceledException)
            {
                process.Kill();
                cancellationToken.ThrowIfCancellationRequested();
                return null;
            }
        }
    }

    /// <summary>
    /// Puts every new file in place, or leaves all targets as they were. On Linux and macOS each target changes in one step,
    /// also while it runs. Windows does not overwrite a running program but lets it be renamed, so there the target is
    /// missing for a moment.
    /// </summary>
    /// <exception cref="CommandException">A file could not be replaced; the targets are what they were before.</exception>
    public static void Replace(IReadOnlyList<Replacement> replacements)
    {
        // Before anything changes, so that the refusal names the folder and the programs stay as they are.
        foreach (var target in replacements.Select(replacement => replacement.Target).Where(File.Exists))
        {
            if (!OperatingSystem.IsWindows() && IsRealFolder(PreviousName(target)))
            {
                throw new CommandException(
                    $"{PreviousName(target)} is a folder, and the backup of {target} cannot be written there. Find out who made it and "
                    + "move it away. The programs are unchanged.",
                    ExitCodes.UnsafeEnvironment);
            }
        }

        var replaced = new Stack<(string Target, string? Previous)>();
        try
        {
            foreach (var (newFile, target) in replacements)
            {
                var previous = File.Exists(target) ? PreviousName(target) : null;
                if (previous is not null && OperatingSystem.IsWindows())
                {
                    File.Move(target, previous, overwrite: true);
                }
                else if (previous is not null)
                {
                    // What is at that name is deleted and not overwritten: a link there would lead the copy to another file, and a
                    // second name of another file would let the copy change that file. The copy is a new file that must not exist.
                    File.Delete(previous);
                    File.Copy(target, previous);
                }

                replaced.Push((target, previous));
                File.Move(newFile, target, overwrite: true);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Restore(replaced, exception);
            throw new CommandException(
                $"The programs could not be replaced and are unchanged: {exception.Message}", ExitCodes.InternalError);
        }

        DeletePrevious(replaced.Select(entry => entry.Target));
    }

    /// <summary>
    /// Deletes what earlier updates left next to the programs. Windows keeps the file of a program that still runs; the next
    /// update removes it.
    /// </summary>
    public static void DeletePrevious(IEnumerable<string> targets)
    {
        foreach (var file in targets.SelectMany(PreviousFiles))
        {
            try
            {
                File.Delete(file);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Still in use. It is only a leftover, and nothing starts it.
            }
        }
    }

    private static void Restore(Stack<(string Target, string? Previous)> replaced, Exception cause)
    {
        while (replaced.TryPop(out var entry))
        {
            try
            {
                if (entry.Previous is null)
                {
                    File.Delete(entry.Target);
                }
                else if (new FileInfo(entry.Previous).LinkTarget is not null)
                {
                    throw new IOException("the copy made a moment ago was replaced by a link");
                }
                else
                {
                    File.Move(entry.Previous, entry.Target, overwrite: true);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                throw new CommandException(
                    $"{entry.Target} could not be replaced ({cause.Message}) and not be restored ({exception.Message}). "
                    + $"Its previous version is {entry.Previous}; rename it back, or run the install script again.",
                    ExitCodes.InternalError);
            }
        }
    }

    /// <summary>
    /// On Windows a new name each time, as the install script does. The program of an earlier update may still run, and then its
    /// file can be neither overwritten nor deleted.
    /// </summary>
    private static string PreviousName(string target) =>
        OperatingSystem.IsWindows() ? $"{target}.old-{Guid.NewGuid():N}" : target + ".old";

    private static bool IsRealFolder(string path)
    {
        var info = new DirectoryInfo(path);
        return info.Exists && info.LinkTarget is null;
    }

    private static string[] PreviousFiles(string target)
    {
        if (!OperatingSystem.IsWindows())
        {
            return [PreviousName(target)];
        }

        try
        {
            return Directory.GetFiles(Path.GetDirectoryName(target)!, $"{Path.GetFileName(target)}.old*");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Whoever may replace the programs need not be allowed to list the folder. The update itself is complete by now.
            return [];
        }
    }

    private static string FileName(string program, string platform) =>
        platform.StartsWith("win-", StringComparison.Ordinal) ? $"{program}.exe" : program;
}
