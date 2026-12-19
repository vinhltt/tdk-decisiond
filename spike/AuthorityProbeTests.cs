using Tdkd.E2E.Tests.Support;
using Tdkd.TestSupport;

namespace Tdkd.E2E.Tests.Windows;

/// <summary>Does the broker reach a public server after the user did what its message says? Runs only on a runner.</summary>
public class AuthorityProbeTests(ITestOutputHelper output)
{
    private const string Origin = "https://www.google.com";

    [Fact]
    public async Task The_advice_about_a_missing_authority_works()
    {
        output.WriteLine(await PowerShellAsync(
            "Remove-ItemProperty HKLM:\\SOFTWARE\\Policies\\Microsoft\\SystemCertificates\\AuthRoot DisableRootAutoUpdate -ErrorAction SilentlyContinue;"
            + "Get-ChildItem Cert:\\LocalMachine\\Root, Cert:\\LocalMachine\\AuthRoot | Where-Object Subject -match 'GTS Root|GlobalSign' | Remove-Item -ErrorAction SilentlyContinue; " + Count));
        await using var user = new BrokerSandbox();
        await user.SetUpWithEndpointAsync(Origin);
        await user.UnlockAsync();
        var missing = await user.AskAsync();
        output.WriteLine($"missing: {missing.ExitCode} {missing.StandardError}");
        output.WriteLine("after the broker tried: " + await PowerShellAsync(Count));
        output.WriteLine(await PowerShellAsync($"(Invoke-WebRequest -UseBasicParsing {Origin}).StatusCode; " + Count));
        var before = await user.AskAsync();
        output.WriteLine($"fetched, same broker: {before.ExitCode} {before.StandardError}");
        await user.UnlockAsync();
        var after = await user.AskAsync();
        output.WriteLine($"fetched, unlocked again: {after.ExitCode} {after.StandardError}");
        Assert.Contains("Invoke-WebRequest", missing.StandardError);
        Assert.DoesNotContain("upstream_tls_failed", after.StandardError);
        Assert.DoesNotContain("Invoke-WebRequest", after.StandardError);
    }

    private const string Count =
        "'roots: ' + @(Get-ChildItem Cert:\\LocalMachine\\Root | Where-Object Subject -match 'GTS Root|GlobalSign').Count";

    private static async Task<string> PowerShellAsync(string script)
    {
        var result = await ProcessRunner.RunAsync("powershell", ["-NoProfile", "-Command", script]);
        return $"[{result.ExitCode}] {result.StandardOutput.Trim()} {result.StandardError.Trim()}";
    }
}
