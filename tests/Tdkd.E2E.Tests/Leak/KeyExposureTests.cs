using Tdkd.Contracts;
using Tdkd.E2E.Tests.Support;
using Tdkd.TestSupport;
using Tdkd.TestSupport.Upstream;

namespace Tdkd.E2E.Tests.Leak;

/// <summary>Looks for the key and the passphrase in everything the programs print and store.</summary>
public class KeyExposureTests
{
    private static readonly (int Status, int ExitCode)[] Answers =
    [
        (200, ExitCodes.Success),
        (302, ExitCodes.UpstreamFailed),
        (400, ExitCodes.UpstreamRequestRejected),
        (401, ExitCodes.UpstreamAuthRejected),
        (402, ExitCodes.UpstreamAuthRejected),
        (403, ExitCodes.UpstreamAuthRejected),
        (404, ExitCodes.UpstreamRequestRejected),
        (429, ExitCodes.UpstreamFailed),
        (500, ExitCodes.UpstreamFailed),
        (503, ExitCodes.UpstreamFailed),
    ];

    [Fact]
    public async Task Neither_success_nor_any_failure_of_the_upstream_shows_a_secret()
    {
        using var authority = new TestCertificateAuthority();
        await using var upstream = await FakeUpstream.StartAsync();
        await using var untrusted = await FakeUpstream.StartAsync(authority.IssueServerCertificate());
        await using var user = new BrokerSandbox();
        var key = await user.SetUpWithEndpointAsync(upstream.Origin);
        var otherKey = await user.AddEndpointAsync(BrokerSandbox.Profile, "sample-tls", untrusted.Origin);
        await user.UnlockAsync();

        foreach (var (status, exitCode) in Answers)
        {
            upstream.Respond = _ => status == 200
                ? SystemOne.Noul()
                : new FakeResponse(status, """{"error":{"message":"sample failure"}}""")
                {
                    // Longer than the client waits, so it reports the failure at once.
                    Headers = new Dictionary<string, string> { ["Retry-After"] = "120", ["Location"] = "/elsewhere" },
                };
            Assert.Equal((status, exitCode), (status, (await user.AskAsync()).ExitCode));
        }

        Assert.Equal(ExitCodes.UpstreamFailed, (await user.AskAsync("--provider", "sample-tls")).ExitCode);
        Assert.Contains("upstream_tls_failed", user.Printed);
        await user.RunClientAsync("status");
        await user.RunClientAsync("models");
        await user.RunVaultCommandAsync(["key", "list"]);
        await user.RunVaultCommandAsync(["endpoint", "list"]);

        // The key was in use all the time, so there was something to leak.
        Assert.Equal(Answers.Length, upstream.Requests.Count);
        Assert.All(upstream.Requests, request => Assert.Equal($"Bearer {key.Value}", request.Headers["Authorization"]));
        Assert.Empty(untrusted.Requests);
        user.AssertNothingLeaked(key, otherKey, user.Passphrase);
    }

    [Fact]
    public async Task A_shell_of_the_same_user_finds_no_secret_in_its_environment_or_in_the_files()
    {
        await using var upstream = await SystemOne.StartAsync();
        await using var user = new BrokerSandbox();
        var key = await user.SetUpWithEndpointAsync(upstream.Origin);
        await user.UnlockAsync();
        Assert.Equal(ExitCodes.Success, (await user.AskAsync()).ExitCode);

        // Both show a variable of the sandbox, so they do print the environment.
        (string Program, string[] Arguments)[] shells = OperatingSystem.IsWindows()
            ? [("cmd.exe", ["/d", "/c", "set"]), ("powershell.exe", ["-NoProfile", "-Command", "cmd /d /c set; Get-Variable"])]
            : [("env", []), ("sh", ["-c", "printenv; set"])];
        foreach (var (program, arguments) in shells)
        {
            Assert.Contains("XDG_RUNTIME_DIR=", (await user.RunAsync(program, arguments)).StandardOutput);
        }

        // The scan has to cover settings, vault, state and log, or it would prove nothing.
        var files = LeakScan.FilesBelow(user.UserDirectory).ToList();
        Assert.All([user.ConfigFile, user.VaultFile, user.IdentityFile, user.AuditLog], file => Assert.Contains(file, files));
        user.AssertNothingLeaked(key, user.Passphrase);
    }

    /// <summary>The products have no option that prints more, and the parser adds none of its own.</summary>
    [Theory]
    [InlineData("--verbose")]
    [InlineData("--debug")]
    [InlineData("-v")]
    [InlineData("[diagram]")]
    [InlineData("[env:SAMPLE=1]")]
    public async Task No_switch_makes_the_programs_talk_about_their_input(string option)
    {
        await using var user = new BrokerSandbox(neverUnlocks: true);
        var pasted = SentinelKey.Create();

        var client = await user.RunClientAsync(option, "status");
        var broker = await user.RunBrokerWithoutTerminalAsync(option, "key", "add", pasted.Value);

        Assert.Equal((ExitCodes.InvalidUsage, ExitCodes.InvalidUsage), (client.ExitCode, broker.ExitCode));
        user.AssertNothingLeaked(pasted);
    }

    [Fact]
    public void The_scan_finds_a_secret_in_every_form_it_claims_to_know()
    {
        using var directory = new TemporaryDirectory();
        var secret = SentinelKey.Create();
        byte[][] forms =
        [
            secret.Bytes,
            System.Text.Encoding.Unicode.GetBytes(secret.Value),
            System.Text.Encoding.ASCII.GetBytes(Convert.ToBase64String(secret.Bytes)),
            System.Text.Encoding.ASCII.GetBytes(Convert.ToBase64String([1, .. secret.Bytes])),
            System.Text.Encoding.ASCII.GetBytes(Convert.ToBase64String([1, 2, .. secret.Bytes])),
        ];
        foreach (var (index, form) in forms.Index())
        {
            File.WriteAllBytes(directory.PathOf($".sample-{index}"), [0xFF, 0x00, .. form, 0x00]);
        }

        Assert.Equal(forms.Length, LeakScan.FilesWith(directory.Root, secret).Count);
        Assert.Empty(LeakScan.FilesWith(directory.Root, SentinelKey.Create()));
    }
}
