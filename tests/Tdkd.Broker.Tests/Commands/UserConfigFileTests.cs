using System.Runtime.Versioning;
using System.Text.Json;
using Tdkd.Broker.Commands;
using Tdkd.Contracts;
using Tdkd.Contracts.Configuration;

namespace Tdkd.Broker.Tests.Commands;

public sealed class UserConfigFileTests : IDisposable
{
    private readonly CommandWorld _world = new();

    private string ConfigFile => _world.Paths.ConfigFile;

    public void Dispose() => _world.Dispose();

    [Fact]
    public void The_first_change_creates_a_file_the_client_reads()
    {
        var file = UserConfigFile.Load(ConfigFile);
        file.SetDefaultProfile("sample-dev");
        file.MapProject("/home/sample/wörk", "sample-work");

        var config = Read();

        Assert.Equal((UserConfig.CurrentSchemaVersion, "sample-dev"), (config.SchemaVersion, config.DefaultProfile));
        Assert.Equal([new ProjectMapping("/home/sample/wörk", "sample-work")], config.Projects);
        Assert.Contains("/home/sample/wörk", _world.ReadConfig());
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(ConfigFile));
        }
    }

    [Fact]
    public void Everything_else_in_the_file_stays()
    {
        _world.WriteConfig(
            """
            {
              "sample_field": {"nested": [1, 2.50, null]},
              "schema_version": 1,
              "projects": [{"path": "/sample/a", "profile": "sample-a", "note": "sample"}, {"path": "/sample/b", "profile": "sample-b"}],
              "local_endpoints": [{"name": "sample-local", "origin": "http://127.0.0.1:8080", "format": "systemone"}]
            }
            """);

        var file = UserConfigFile.Load(ConfigFile);
        file.MapProject("/sample/a", "sample-new");
        file.MapProject("/sample/c", "sample-c");
        file.SetDefaultProfile("sample-dev");
        file.SetDefaultProfile(null);

        using var document = JsonDocument.Parse(_world.ReadConfig());
        Assert.Equal("""{"nested":[1,2.50,null]}""", Compact(document.RootElement.GetProperty("sample_field")));
        Assert.Equal("sample", document.RootElement.GetProperty("projects")[0].GetProperty("note").GetString());
        var config = Read();
        Assert.Equal(
            [new("/sample/a", "sample-new"), new("/sample/b", "sample-b"), new ProjectMapping("/sample/c", "sample-c")], config.Projects);
        Assert.Equal("sample-local", Assert.Single(config.LocalEndpoints).Name);
        Assert.Null(config.DefaultProfile);
        Assert.Equal([ConfigFile], Directory.EnumerateFiles(Path.GetDirectoryName(ConfigFile)!));
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{\"schema_version\":1,")]
    [InlineData("{\"schema_version\":2}")]
    [InlineData("{\"schema_version\":1,\"projects\":[null]}")]
    [InlineData("{\"schema_version\":1,\"projects\":\"sample\"}")]
    [InlineData("{\"default_profile\":\"a\",\"default_profile\":\"b\"}")]
    public async Task A_damaged_file_is_left_as_it_is(string content)
    {
        _world.WriteConfig(content);

        var chosen = await _world.RunAsync(new UserAtTerminal(), "profile", "set-default", "sample-dev");
        var bound = await _world.RunAsync(new UserAtTerminal(), "profile", "bind", _world.PathOf(), "sample-dev");

        Assert.Equal((ExitCodes.InternalError, ""), (chosen.ExitCode, chosen.Output));
        Assert.Contains(ConfigFile, chosen.Error);
        Assert.Contains("left as it is", chosen.Error);
        Assert.Equal(ExitCodes.InternalError, bound.ExitCode);
        Assert.Equal(content, _world.ReadConfig());
    }

    [Fact]
    public async Task A_damaged_file_stops_a_command_before_the_vault_changes()
    {
        _world.WithVault().WriteConfig("sample");
        var before = _world.Generation;

        var added = await _world.RunAsync(_world.UserWithPassphrase, "profile", "add", "sample-dev");

        Assert.Equal(ExitCodes.InternalError, added.ExitCode);
        Assert.Equal(before, _world.Generation);
    }

    [Fact]
    public void A_link_to_the_file_stays_a_link()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Creating a link needs a privilege on Windows");
        var target = _world.PathOf("settings.json");
        File.WriteAllText(target, """{"schema_version":1}""");
        Directory.CreateDirectory(Path.GetDirectoryName(ConfigFile)!);
        File.CreateSymbolicLink(ConfigFile, target);

        UserConfigFile.Load(ConfigFile).SetDefaultProfile("sample-dev");

        Assert.Equal(target, new FileInfo(ConfigFile).LinkTarget);
        Assert.Contains("sample-dev", File.ReadAllText(target));
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void A_new_folder_is_for_the_user_only()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows has no such permissions");

        UserConfigFile.Load(ConfigFile).SetDefaultProfile("sample-dev");

        Assert.Equal(
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
            File.GetUnixFileMode(Path.GetDirectoryName(ConfigFile)!));
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void A_folder_that_exists_keeps_its_permissions()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows has no such permissions");
        const UnixFileMode chosen = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
            | UnixFileMode.GroupRead | UnixFileMode.GroupExecute;
        var folder = Directory.CreateDirectory(Path.GetDirectoryName(ConfigFile)!).FullName;
        File.SetUnixFileMode(folder, chosen);

        UserConfigFile.Load(ConfigFile).SetDefaultProfile("sample-dev");

        Assert.Equal(chosen, File.GetUnixFileMode(folder));
    }

    private static string Compact(JsonElement element) => JsonSerializer.Serialize(element);

    private UserConfig Read() =>
        JsonSerializer.Deserialize(File.ReadAllText(ConfigFile), ContractsJsonContext.Default.UserConfig)!;
}
