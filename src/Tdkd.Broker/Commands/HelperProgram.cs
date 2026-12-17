using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Tdkd.Broker.Terminal;
using Tdkd.Vault.Payload;

namespace Tdkd.Broker.Commands;

/// <summary>
/// Checks a program that will print a key, and shows it to the user. The broker runs it at every unlock with the user's
/// rights, so nobody else may be able to change it, and the user agrees to exactly what is stored.
/// </summary>
internal static partial class HelperProgram
{
    private const UnixFileMode AnyExecute = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
    private const UnixFileMode OthersWrite = UnixFileMode.GroupWrite | UnixFileMode.OtherWrite;

    private const int MaxPathBytes = 4096; // PATH_MAX on Linux; macOS has 1024.

    /// <param name="commandLine">The path of the program and its arguments.</param>
    /// <exception cref="CommandException">The program cannot be used; the message says why.</exception>
    public static HelperKey Inspect(IReadOnlyList<string> commandLine, IReadOnlyList<string> passedVariables)
    {
        if (commandLine.Count == 0)
        {
            throw new CommandException("--source exec needs the helper after --, for example: -- /usr/local/bin/sample-vault read gemini");
        }

        if (!Path.IsPathFullyQualified(commandLine[0]))
        {
            throw new CommandException("The helper needs an absolute path, so that no other program can take its place.");
        }

        var file = Resolve(commandLine[0]);
        if (file is null || !File.Exists(file))
        {
            throw new CommandException("There is no program at the path of the helper.");
        }

        if (!OperatingSystem.IsWindows())
        {
            RefuseUnlessExecutable(file);
            RefuseIfOthersCanReplace(file);
        }

        using var content = File.OpenRead(file);
        RefuseScript(content, file);
        return new HelperKey
        {
            FileName = file,
            Sha256 = Convert.ToHexStringLower(SHA256.HashData(content)),
            Arguments = [.. commandLine.Skip(1)],
            PassedVariables = [.. passedVariables.Distinct(StringComparer.Ordinal)],
        };
    }

    /// <exception cref="OperationCanceledException">The user did not agree.</exception>
    public static void RequireConsent(HelperKey helper, string provider, IUserTerminal terminal)
    {
        terminal.WriteParagraph($"Every unlock will run this program as you and take the key of {provider} from its output:");
        terminal.WriteLine($"  Program:   {VisibleText.Of(helper.FileName)}");
        terminal.WriteLine($"  SHA-256:   {helper.Sha256}");
        terminal.WriteLine($"  Arguments: {ListOrNone(helper.Arguments.Select(VisibleText.Quoted), " ")}");
        terminal.WriteLine($"  Variables: {ListOrNone(helper.PassedVariables, ", ")}");
        terminal.WriteParagraph("When the program changes, for example after an update, unlock refuses it until you add it again.");
        terminal.RequireConsent("Let the broker run it?");
    }

    private static string ListOrNone(IEnumerable<string> items, string separator)
    {
        var all = string.Join(separator, items);
        return all.Length == 0 ? "none" : all;
    }

    /// <summary>The checksum would cover only the script, not the interpreter that its first line starts.</summary>
    private static void RefuseScript(FileStream content, string file)
    {
        Span<byte> start = stackalloc byte[2];
        var isScript = content.ReadAtLeast(start, start.Length, throwOnEndOfStream: false) == start.Length
            && start.SequenceEqual("#!"u8);
        content.Position = 0;
        if (isScript)
        {
            throw new CommandException(
                $"{VisibleText.Of(file)} is a script, and its checksum would not cover the interpreter that runs it. Name the "
                + "interpreter as the helper and the script as its first argument; only the interpreter is checked then.");
        }
    }

    private static void RefuseUnlessExecutable(string file)
    {
        if ((ModeOf(file) & AnyExecute) == 0)
        {
            throw new CommandException($"{VisibleText.Of(file)} is not executable.");
        }
    }

    /// <summary>
    /// Whoever can write to the program or to a directory above it can put another program there between the check of its
    /// checksum and its start.
    /// </summary>
    private static void RefuseIfOthersCanReplace(string file)
    {
        RefuseIfWritable(file, file, allowSticky: false);
        var parent = Path.GetDirectoryName(file);
        for (var directory = parent; directory is not null; directory = Path.GetDirectoryName(directory))
        {
            // Further up, the sticky bit, as on /tmp, keeps others from replacing a directory that is not theirs.
            RefuseIfWritable(directory, file, allowSticky: directory != parent);
        }
    }

    private static void RefuseIfWritable(string path, string file, bool allowSticky)
    {
        var mode = ModeOf(path);
        if ((mode & OthersWrite) == 0 || (allowSticky && mode.HasFlag(UnixFileMode.StickyBit)))
        {
            return;
        }

        throw new CommandException(
            $"Other users can change {VisibleText.Of(path)}, so the helper {VisibleText.Of(file)} is refused. If only you "
            + "should change it, remove the write permission of group and others: chmod go-w <path>");
    }

    private static UnixFileMode ModeOf(string path) =>
        OperatingSystem.IsWindows() ? UnixFileMode.None : File.GetUnixFileMode(path);

    /// <summary>
    /// Returns the path with every link in it resolved, so that a link that changes later changes nothing here. Returns
    /// null when there is no such file or it cannot be reached.
    /// </summary>
    private static string? Resolve(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            return File.Exists(path) ? File.ResolveLinkTarget(path, returnFinalTarget: true)?.FullName ?? Path.GetFullPath(path) : null;
        }

        var resolved = new byte[MaxPathBytes];
        return realpath(path, ref resolved[0]) == 0
            ? null
            : Encoding.UTF8.GetString(resolved.AsSpan(0, resolved.AsSpan().IndexOf((byte)0)));
    }

    [LibraryImport("libc", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint realpath(string path, ref byte resolved);
}
