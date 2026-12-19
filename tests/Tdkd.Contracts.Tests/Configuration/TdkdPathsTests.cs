using Tdkd.Contracts.Configuration;

namespace Tdkd.Contracts.Tests.Configuration;

public class TdkdPathsTests
{
    [Fact]
    public void Linux_defaults_follow_xdg()
    {
        Assert.Equal(
            new TdkdPaths(
                "/home/sample/.config/tdkd/config.json",
                "/home/sample/.local/share/tdkd",
                "/home/sample/.local/state/tdkd",
                "/home/sample/.local/state/tdkd/run"),
            TdkdPaths.For(Linux([])));
    }

    [Fact]
    public void Linux_honours_absolute_xdg_variables()
    {
        Assert.Equal(
            new TdkdPaths("/c/tdkd/config.json", "/d/tdkd", "/s/tdkd", "/r/tdkd"),
            TdkdPaths.For(Linux(new()
            {
                ["XDG_CONFIG_HOME"] = "/c",
                ["XDG_DATA_HOME"] = "/d/",
                ["XDG_STATE_HOME"] = "/s",
                ["XDG_RUNTIME_DIR"] = "/r",
            })));
    }

    [Theory]
    [InlineData("")]
    [InlineData("relative/dir")]
    public void Linux_ignores_xdg_variables_that_are_not_absolute(string value)
    {
        Assert.Equal(TdkdPaths.For(Linux([])), TdkdPaths.For(Linux(new()
        {
            ["XDG_CONFIG_HOME"] = value,
            ["XDG_DATA_HOME"] = value,
            ["XDG_STATE_HOME"] = value,
            ["XDG_RUNTIME_DIR"] = value,
        })));
    }

    [Theory]
    [InlineData(null, "/run/user/1000/tdkd")]
    [InlineData("", "/run/user/1000/tdkd")]
    [InlineData("relative/dir", "/run/user/1000/tdkd")]
    [InlineData("/run/user/1000", "/run/user/1000/tdkd")]
    [InlineData("/r", "/r/tdkd")]
    public void The_folder_of_the_session_counts_when_the_variable_names_none(string? variable, string runtime)
    {
        var user = new UserEnvironment(
            OsFamily.Linux, "/home/sample", "sample", name => name == "XDG_RUNTIME_DIR" ? variable : null)
        {
            SessionDirectory = "/run/user/1000",
        };

        Assert.Equal(TdkdPaths.For(Linux([])) with { RuntimeDirectory = runtime }, TdkdPaths.For(user));
    }

    [Fact]
    public void Mac_uses_application_support()
    {
        const string root = "/Users/sample/Library/Application Support/tdkd";

        Assert.Equal(
            new TdkdPaths($"{root}/config.json", root, $"{root}/state", $"{root}/run"),
            TdkdPaths.For(new UserEnvironment(OsFamily.MacOS, "/Users/sample", "sample", _ => null)));
    }

    [Theory]
    [InlineData(null, @"C:\Users\sample\AppData\Local\tdkd")]
    [InlineData(@"D:\Local", @"D:\Local\tdkd")]
    public void Windows_uses_local_app_data(string? localAppData, string root)
    {
        var user = new UserEnvironment(OsFamily.Windows, @"C:\Users\sample", "sample",
            name => name == "LOCALAPPDATA" ? localAppData : null);

        Assert.Equal(
            new TdkdPaths($@"{root}\config.json", root, $@"{root}\state", $@"{root}\run"),
            TdkdPaths.For(user));
    }

    private static UserEnvironment Linux(Dictionary<string, string> variables) =>
        new(OsFamily.Linux, "/home/sample", "sample", variables.GetValueOrDefault);
}
