using System.Runtime.Versioning;
using Tdkd.E2E.Tests.Install;
using Tdkd.E2E.Tests.Support;

namespace Tdkd.E2E.Tests.Windows;

/// <summary>The install script never asks Windows for more rights. Someone without them learns what to do instead.</summary>
[SupportedOSPlatform("windows")]
public sealed class SystemInstallTests
{
    public SystemInstallTests() => Requirements.StandardWindowsUser();

    [Theory]
    [InlineData("pwsh")]
    [InlineData("powershell")]
    public async Task Installing_for_the_system_needs_an_administrator(string shell)
    {
        using var user = new InstallUser();

        var result = await InstallScript.Released.RunAsync(user, "http://127.0.0.1:9", shell, ["-System"]);

        Assert.NotEqual(0, result.ExitCode);
        InstallScript.AssertSays("Open PowerShell with \"Run as administrator\"", result.StandardError);
        Assert.Empty(user.InstalledFiles);
        Assert.False(Directory.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "tdkd")));
    }
}
