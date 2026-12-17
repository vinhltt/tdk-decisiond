using System.Runtime.Versioning;
using Tdkd.Broker.Hardening.Windows;

namespace Tdkd.Broker.Tests.Hardening.Windows;

public class WindowsEnvironmentTests
{
    [Fact]
    [SupportedOSPlatform("windows")]
    public void Only_what_the_broker_needs_is_taken_over()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Asks Windows for its folder");
        var variables = new Dictionary<string, string>
        {
            ["LOCALAPPDATA"] = @"C:\Users\sample\AppData\Local",
            ["USERPROFILE"] = @"C:\Users\sample",
            ["TEMP"] = "",
            ["PATH"] = @"C:\sample",
            ["DOTNET_gcServer"] = "1",
            ["HTTPS_PROXY"] = "http://sample.example",
            ["SAMPLE_KEY"] = "sample",
            ["SystemRoot"] = @"C:\sample",
            ["SystemDrive"] = "X:",
        };

        var built = WindowsEnvironment.Build(variables.GetValueOrDefault);

        // Windows expands SystemRoot to find its libraries, so that value comes from the system.
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        Assert.Equal(
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["LOCALAPPDATA"] = @"C:\Users\sample\AppData\Local",
                ["USERPROFILE"] = @"C:\Users\sample",
                ["SystemRoot"] = windows,
                ["SystemDrive"] = windows[..2],
            },
            built,
            new SameVariables());
        Assert.Empty(WindowsEnvironment.UnexpectedNames(built.Keys, []));
    }

    [Fact]
    public void The_case_of_a_name_does_not_matter()
    {
        string[] present = ["SYSTEMROOT", "userprofile", "Path", "Sample_Key", "DOTNET_gcServer", "HOME"];

        Assert.Equal(["Path", "DOTNET_gcServer", "HOME"], WindowsEnvironment.UnexpectedNames(present, ["SAMPLE_KEY"]));
    }

    private sealed class SameVariables : IEqualityComparer<Dictionary<string, string>>
    {
        public bool Equals(Dictionary<string, string>? first, Dictionary<string, string>? second) =>
            first!.Count == second!.Count
            && first.All(variable => second.TryGetValue(variable.Key, out var value)
                && string.Equals(value, variable.Value, StringComparison.OrdinalIgnoreCase));

        public int GetHashCode(Dictionary<string, string> variables) => variables.Count;
    }
}
