using Tdkd.E2E.Tests.Support;
using Tdkd.TestSupport;

namespace Tdkd.E2E.Tests.Windows;

/// <summary>Who makes Windows fetch a missing authority: the broker that checks a certificate, or only PowerShell?</summary>
public class AuthorityProbeTests(ITestOutputHelper output)
{
    private const string Origin = "https://www.google.com";

    private const string Count =
        "'roots: ' + @(Get-ChildItem Cert:\\LocalMachine\\Root, Cert:\\LocalMachine\\AuthRoot | Where-Object Subject -match 'GTS Root|GlobalSign').Count";

    private const string Remove =
        "Remove-ItemProperty HKLM:\\SOFTWARE\\Policies\\Microsoft\\SystemCertificates\\AuthRoot DisableRootAutoUpdate -ErrorAction SilentlyContinue;"
        + "Get-ChildItem Cert:\\LocalMachine\\Root, Cert:\\LocalMachine\\AuthRoot | Where-Object Subject -match 'GTS Root|GlobalSign' | Remove-Item -ErrorAction SilentlyContinue; "
        + Count;

    [Fact]
    public async Task Who_fetches_the_authority()
    {
        await using var user = new BrokerSandbox();
        await user.SetUpWithEndpointAsync(Origin);

        output.WriteLine("removed: " + await PowerShellAsync(Remove));
        await WatchAsync("nobody asks");

        await user.UnlockAsync();
        await WatchAsync("broker unlocked");
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            var answer = await user.AskAsync();
            output.WriteLine($"broker asked {attempt}: {answer.ExitCode} {answer.StandardError}");
            await WatchAsync($"after attempt {attempt}");
        }

        await user.UnlockAsync();
        var again = await user.AskAsync();
        output.WriteLine($"unlocked again without PowerShell: {again.ExitCode} {again.StandardError}");

        output.WriteLine("removed: " + await PowerShellAsync(Remove));
        await WatchAsync("nobody asks");
        output.WriteLine(await PowerShellAsync($"(Invoke-WebRequest -UseBasicParsing {Origin}).StatusCode; " + Count));
    }

    private async Task WatchAsync(string what)
    {
        for (var round = 0; round < 3; round++)
        {
            output.WriteLine($"{what}, {DateTime.UtcNow:HH:mm:ss}: {await PowerShellAsync(Count)}");
            await Task.Delay(3000);
        }
    }

    private static async Task<string> PowerShellAsync(string script)
    {
        var result = await ProcessRunner.RunAsync("powershell", ["-NoProfile", "-Command", script]);
        return $"[{result.ExitCode}] {result.StandardOutput.Trim()} {result.StandardError.Trim()}";
    }
}
