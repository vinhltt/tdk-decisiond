using Tdkd.Contracts;
using Tdkd.TestSupport;
using Tdkd.TestSupport.Pty;

namespace Tdkd.E2E.Tests.Install;

/// <summary>
/// Runs the published programs with and without <c>XDG_RUNTIME_DIR</c>. That needs the folder of the login session at its
/// real place, where the broker of the person who runs the tests may listen, so it happens in a container.
/// </summary>
public sealed class SessionFolderTests : IDisposable
{
    private const string Image = "docker.io/library/alpine:3";
    private const string Session = "/run/user/0";
    private const string Programs = "/programs";

    private readonly TemporaryDirectory _directory = new();
    private readonly SentinelKey _passphrase = SentinelKey.Create();

    public void Dispose() => _directory.Dispose();

    [Theory]
    [InlineData($"XDG_RUNTIME_DIR={Session}", "")]
    [InlineData("", $"XDG_RUNTIME_DIR={Session}")]
    public async Task A_program_that_lost_the_variable_uses_the_same_broker(string unlockSetting, string otherSetting)
    {
        var screen = await RunAsync(
            $"""
            mkdir -p -m 700 {Session}
            {unlockSetting} tdkd-broker unlock
            ls {Session}/tdkd
            {otherSetting} tdkd status
            {otherSetting} tdkd-broker lock
            {unlockSetting} tdkd status
            """);

        Assert.Contains("broker.sock", screen);
        Assert.Contains("broker: unlocked", screen);
        Assert.Contains("Locked: the keys are wiped", screen);
        Assert.Contains("broker: locked or not running", screen[screen.IndexOf("Locked:", StringComparison.Ordinal)..]);
    }

    [Theory]
    [InlineData($"mkdir -p -m 755 {Session}")]
    [InlineData($"mkdir -p -m 700 {Session} && chown nobody {Session}")]
    [InlineData($"mkdir -p /run/user && mkdir -m 700 /sample && ln -s /sample {Session}")]
    [InlineData("true")]
    public async Task A_session_folder_that_is_not_private_is_not_used(string prepare)
    {
        var screen = await RunAsync(
            $"""
            {prepare}
            tdkd-broker unlock
            ls ~/.local/state/tdkd/run
            [ -e {Session}/tdkd ] || echo not in the session folder
            tdkd status
            tdkd-broker lock
            """);

        Assert.Contains("broker.sock", screen);
        Assert.Contains("not in the session folder", screen);
        Assert.Contains("broker: unlocked", screen);
        Assert.Contains("Locked: the keys are wiped", screen);
    }

    /// <summary>Creates a vault with one endpoint and then runs <paramref name="commands"/>, all in one terminal.</summary>
    private async Task<string> RunAsync(string commands)
    {
        InstallSmoke.RequireContainers();
        var passphrase = _passphrase.WriteTo(_directory);
        var setup = $"""
            export PATH={Programs}:$PATH
            tdkd-broker setup
            tdkd-broker profile add sample-dev
            tdkd-broker endpoint add sample-gw --profile sample-dev --origin http://127.0.0.1:9 --format systemone --auth-header Authorization
            """;
        var programs = Path.GetFullPath(Path.GetDirectoryName(PublishedBinaries.Broker)!);

        var result = await PtyHarness.RunAsync(new PtyCommand(
            "podman",
            [
                "run", "--rm", "--interactive", "--tty", "--network", "none", "--volume", $"{programs}:{Programs}:ro", Image,
                "sh", "-c", $"{setup}\n{commands}",
            ])
        {
            KeepsLoginSession = true,
            Timeout = TimeSpan.FromMinutes(3),
            Steps =
            [
                PtyStep.TypeText("Generate a strong passphrase for you? [Y/n] ", "n\n"),
                PtyStep.TypeFile("New passphrase: ", passphrase),
                PtyStep.TypeFile("Type it again: ", passphrase),
                PtyStep.TypeText("Create a recovery key? [Y/n] ", "n\n"),
                PtyStep.TypeFile("Vault passphrase: ", passphrase),
                PtyStep.TypeFile("Vault passphrase: ", passphrase),
                PtyStep.TypeText("Enter for none): ", "\n"),
                PtyStep.TypeFile("Vault passphrase: ", passphrase),
            ],
        });

        Assert.Equal((ExitCodes.Success, false), (result.ExitCode, _passphrase.IsIn(result.Screen)));
        return result.Screen;
    }
}
