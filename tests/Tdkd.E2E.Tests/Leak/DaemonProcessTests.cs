using Tdkd.Contracts;
using Tdkd.E2E.Tests.MacOS;
using Tdkd.E2E.Tests.Support;

namespace Tdkd.E2E.Tests.Leak;

/// <summary>What the running broker leaves open to other programs.</summary>
public class DaemonProcessTests
{
    private const UnixFileMode OwnerFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    public DaemonProcessTests() => Assert.SkipWhen(
        OperatingSystem.IsWindows(),
        "File modes and sessions are those of Unix. On Windows, the launcher, the pipe and the process have their own tests");

    [Fact]
    public async Task Only_the_owner_reaches_the_socket_and_the_files()
    {
        await using var upstream = await SystemOne.StartAsync();
        await using var user = new BrokerSandbox();
        await user.SetUpWithEndpointAsync(upstream.Origin);
        await user.UnlockAsync();

        Assert.Equal(OwnerFile | UnixFileMode.UserExecute, ModeOf(Path.GetDirectoryName(user.Address)!));
        Assert.All(
            [user.Address, user.AuditLog, user.VaultFile, user.IdentityFile, user.ConfigFile],
            file => Assert.Equal((file, OwnerFile), (file, ModeOf(file))));
    }

    [Fact]
    public async Task The_daemon_leaves_the_terminal_and_opens_no_diagnostics_socket()
    {
        await using var upstream = await SystemOne.StartAsync();
        await using var user = new BrokerSandbox();
        await user.SetUpWithEndpointAsync(upstream.Origin);

        var daemon = await user.UnlockAsync();

        if (OperatingSystem.IsMacOS())
        {
            // "s" stands for the leader of a session, and "??" for no terminal.
            Assert.Contains('s', MacProcesses.Field(daemon, "state")!);
            Assert.Equal("??", MacProcesses.Field(daemon, "tty"));
        }
        else
        {
            var stat = File.ReadAllText($"/proc/{daemon}/stat");
            var fields = stat[(stat.LastIndexOf(')') + 2)..].Split(' ');
            Assert.Equal(($"{daemon}", "0"), (fields[3], fields[4])); // Leads its own session, which has no terminal.
        }

        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.GetTempPath(), $"dotnet-diagnostic-{daemon}-*"));
        Assert.Equal(ExitCodes.Success, (await user.AskAsync()).ExitCode);
    }

    /// <summary>On Linux, only the broker without protection lets another process see this; the code is the same in both.</summary>
    [Fact]
    public async Task The_daemon_keeps_neither_the_streams_nor_the_directory_of_the_shell()
    {
        await using var upstream = await SystemOne.StartAsync();
        await using var user = new BrokerSandbox(PublishedBinaries.UnprotectedBroker);
        await user.SetUpWithEndpointAsync(upstream.Origin);

        var daemon = await user.UnlockAsync();

        var (directory, streams) = OperatingSystem.IsMacOS()
            ? MacProcesses.OpenFiles(daemon)
            : (new FileInfo($"/proc/{daemon}/cwd").LinkTarget,
                [.. new[] { 0, 1, 2 }.Select(stream => new FileInfo($"/proc/{daemon}/fd/{stream}").LinkTarget)]);
        Assert.Equal("/", directory);
        Assert.Equal(["/dev/null", "/dev/null", "/dev/null"], streams);
    }

    private static UnixFileMode ModeOf(string path) =>
        OperatingSystem.IsWindows() ? throw new PlatformNotSupportedException() : File.GetUnixFileMode(path);
}
