using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using Tdkd.TestSupport;
using Tdkd.Vault.Payload;

namespace Tdkd.Broker.Tests.KeySources;

/// <summary>Programs and open files of the system, as a helper program meets them.</summary>
[SupportedOSPlatform("linux")]
internal static class LinuxProgram
{
    public const string Shell = "/bin/sh";

    private const int WriteOnly = 1; // O_WRONLY
    private const int NonBlocking = 0x800; // O_NONBLOCK

    public static HelperKey Helper(string fileName, IReadOnlyList<string> arguments, params string[] passedVariables) => new()
    {
        FileName = fileName,
        Sha256 = HashOf(fileName),
        Arguments = arguments,
        PassedVariables = passedVariables,
    };

    /// <summary>The shell as a helper. The broker starts it like any other program; only the script makes it a shell.</summary>
    public static HelperKey ShellHelper(string script, params string[] arguments) =>
        Helper(Shell, ["-c", script, .. arguments]);

    public static string HashOf(string file) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(file)));

    /// <summary>
    /// Copies a program of the system to a file that this user owns and may change. The file keeps its name, because some
    /// systems have one program for all their commands, which goes by the name it is started with.
    /// </summary>
    /// <inheritdoc cref="Write" path="/remarks"/>
    public static string CopyOf(string program, TemporaryDirectory directory)
    {
        var copy = directory.PathOf(Path.GetFileName(program));
        RunWriter("/bin/cp", program, copy);
        File.SetUnixFileMode(copy, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return copy;
    }

    /// <summary>Writes a file that the broker looks at right afterwards.</summary>
    /// <remarks>
    /// Another program writes it. A descriptor of this process would be inherited for a moment by any program that a test running
    /// at the same time starts, and the file would count as open for writing until then.
    /// </remarks>
    public static void Write(string file, string content) => RunWriter(Shell, "-c", "printf %s \"$1\" >\"$2\"", "sh", content, file);

    /// <inheritdoc cref="Write"/>
    public static void Append(string file, string content) => RunWriter(Shell, "-c", "printf %s \"$1\" >>\"$2\"", "sh", content, file);

    /// <summary>Opens a file the way a process does that does not want to wait for it. Returns false when it is refused.</summary>
    public static bool TryOpenForWriting(string file)
    {
        var descriptor = open(file, WriteOnly | NonBlocking);
        if (descriptor < 0)
        {
            return false;
        }

        _ = close(descriptor);
        return true;
    }

    /// <summary>Returns a second descriptor for an open file, one that every child process inherits.</summary>
    public static int CreateInheritedDescriptor(FileStream file) => dup((int)file.SafeFileHandle.DangerousGetHandle());

    public static void CloseDescriptor(int descriptor) => _ = close(descriptor);

    public static void CreateNamedPipe(string path) => Assert.Equal(0, mkfifo(path, 0b110_000_000));

    /// <summary>True when the process has ended, also when nobody has collected it yet.</summary>
    public static async Task<bool> HasEndedAsync(int process)
    {
        for (var attempt = 0; attempt < 250; attempt++)
        {
            try
            {
                var status = await File.ReadAllTextAsync($"/proc/{process}/stat");
                if (status[(status.LastIndexOf(')') + 2)..].StartsWith('Z'))
                {
                    return true;
                }
            }
            catch (IOException)
            {
                return true;
            }

            await Task.Delay(20);
        }

        return false;
    }

    private static void RunWriter(string program, params string[] arguments)
    {
        using var writer = Process.Start(program, arguments);
        writer.WaitForExit();
        Assert.Equal(0, writer.ExitCode);
    }

    [DllImport("libc")]
    private static extern int open(string path, int flags);

    [DllImport("libc")]
    private static extern int close(int descriptor);

    [DllImport("libc")]
    private static extern int dup(int descriptor);

    [DllImport("libc")]
    private static extern int mkfifo(string path, uint mode);
}
