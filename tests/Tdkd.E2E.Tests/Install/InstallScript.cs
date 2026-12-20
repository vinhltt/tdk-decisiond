using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using Tdkd.TestSupport;

namespace Tdkd.E2E.Tests.Install;

/// <summary>The install script of this system, and runs of it that can only change a temporary folder.</summary>
internal sealed partial class InstallScript
{
    private static readonly string FileName = OperatingSystem.IsWindows() ? "install.ps1" : "install.sh";

    private InstallScript(string text) => Text = text;

    public string Text { get; }

    /// <summary>The script exactly as it is released; it trusts only the release key.</summary>
    public static InstallScript Released { get; } =
        new(File.ReadAllText(RepositoryRoot.PathOf("install", FileName)).ReplaceLineEndings("\n"));

    /// <summary>
    /// A copy that trusts another key. Changing the text is the only way, because the script takes no key from outside.
    /// </summary>
    public static InstallScript Trusting(string publicKeyPem)
    {
        Assert.Single(PublicKeyBlock().Matches(Released.Text));
        return new InstallScript(PublicKeyBlock().Replace(Released.Text, publicKeyPem.ReplaceLineEndings("\n").Trim()));
    }

    public static InstallScript Downloaded(string text) => new(text);

    /// <summary>A copy that takes another folder for Program Files, so that a test may choose who can change it.</summary>
    public InstallScript WithProgramFilesAt(string folder)
    {
        const string question = "[Environment]::GetFolderPath('ProgramFiles')";
        Assert.Equal(2, Text.Split(question).Length);
        return new InstallScript(Text.Replace(question, $"'{folder}'"));
    }

    /// <summary>A copy in which one piece of the text is another, so that a test can stand in for a tool of another system.</summary>
    public InstallScript Replacing(string text, string replacement)
    {
        Assert.Equal(2, Text.Split(text).Length);
        return new InstallScript(Text.Replace(text, replacement));
    }

    public InstallScript CutAfter(int length) => new(Text[..length]);

    /// <summary>The shells that must be able to run the script; a test skips the ones this machine does not have.</summary>
    public static TheoryData<string> Shells =>
        OperatingSystem.IsWindows() ? ["pwsh", "powershell"] : ["sh", "dash", "busybox"];

    /// <param name="user">The temporary folder that takes the place of the user's own.</param>
    /// <param name="baseUrl">The local server, or null for GitHub.</param>
    public async Task<ProcessResult> RunAsync(
        InstallUser user, string? baseUrl, string shell, IReadOnlyList<string> arguments, string? path = null,
        IReadOnlyDictionary<string, string?>? variables = null)
    {
        Assert.SkipUnless(IsInstalled(shell), $"This machine has no {shell}");
        var environment = new Dictionary<string, string?>
        {
            ["TDKD_INSTALL_BASE_URL"] = baseUrl,
            [OperatingSystem.IsWindows() ? "LOCALAPPDATA" : "HOME"] = user.Home,
        };
        if (path is not null)
        {
            environment["PATH"] = path;
        }

        foreach (var (name, value) in variables ?? new Dictionary<string, string?>())
        {
            environment[name] = value;
        }

        if (OperatingSystem.IsWindows())
        {
            var file = user.PathOf("install.ps1");
            await File.WriteAllTextAsync(file, Text);
            return await ProcessRunner.RunAsync(
                shell,
                ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", file, .. arguments],
                new ProcessOptions { Environment = environment, Timeout = TimeSpan.FromMinutes(3) });
        }

        // Through a pipe, as "curl ... | sh -s -- --version 1.0.0" does it.
        string[] options = [.. shell == "busybox" ? new[] { "sh" } : [], "-s", "--", .. arguments];
        return await ProcessRunner.RunAsync(
            FindProgram(shell)!,
            options,
            new ProcessOptions { Environment = environment, StandardInput = Text, Timeout = TimeSpan.FromMinutes(3) });
    }

    public static string? FindProgram(string name) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Select(folder => Path.Combine(folder, OperatingSystem.IsWindows() ? $"{name}.exe" : name))
            .FirstOrDefault(File.Exists);

    /// <summary>
    /// PowerShell colors its error messages and breaks them anywhere to fit a window, so there the spaces do not count.
    /// </summary>
    public static void AssertSays(string expected, string actual)
    {
        if (OperatingSystem.IsWindows())
        {
            expected = Decoration().Replace(expected, "");
            actual = Decoration().Replace(actual, "");
        }

        Assert.Contains(expected, actual);
    }

    private static bool IsInstalled(string shell) => FindProgram(shell) is not null;

    [GeneratedRegex(@"\x1b\[[0-9;]*m|\||\s")]
    private static partial Regex Decoration();

    [GeneratedRegex("-----BEGIN PUBLIC KEY-----\n[A-Za-z0-9+/=\n]+-----END PUBLIC KEY-----")]
    private static partial Regex PublicKeyBlock();
}

/// <summary>A user who exists only in one test: an empty home folder, and on Windows a PATH that is put back at the end.</summary>
internal sealed class InstallUser : IDisposable
{
    private readonly TemporaryDirectory _directory = new();
    private readonly StoredPath? _path = OperatingSystem.IsWindows() ? StoredPath.OfUser() : null;

    public InstallUser()
    {
        Home = Directory.CreateDirectory(_directory.PathOf("home")).FullName;
        InstallFolder = OperatingSystem.IsWindows()
            ? System.IO.Path.Combine(Home, "tdkd", "bin")
            : System.IO.Path.Combine(Home, ".local", "bin");
    }

    public string Home { get; }

    public string InstallFolder { get; }

    [SupportedOSPlatform("windows")]
    public StoredPath Path => _path!;

    public string Client => ProgramPath("tdkd");

    public string Broker => ProgramPath("tdkd-broker");

    public string PathOf(params string[] parts) => _directory.PathOf(parts);

    /// <summary>
    /// Everything in the install folder, hidden files included. Shortest path first: sorted as text, the client and the broker
    /// would change places on Windows, where the names end in <c>.exe</c>.
    /// </summary>
    public IReadOnlyList<string> InstalledFiles => Directory.Exists(InstallFolder)
        ? [.. Directory.EnumerateFileSystemEntries(InstallFolder).OrderBy(path => path.Length)]
        : [];

    public void Dispose()
    {
        if (OperatingSystem.IsWindows())
        {
            _path?.Dispose();
        }

        _directory.Dispose();
    }

    private string ProgramPath(string name) =>
        System.IO.Path.Combine(InstallFolder, OperatingSystem.IsWindows() ? $"{name}.exe" : name);
}
