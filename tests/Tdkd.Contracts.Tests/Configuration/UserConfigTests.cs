using System.Text.Json;
using Tdkd.Contracts.Configuration;
using Tdkd.Contracts.Upstream;

namespace Tdkd.Contracts.Tests.Configuration;

public class UserConfigTests
{
    [Fact]
    public void Reads_the_documented_shape()
    {
        const string json =
            """
            {
              "schema_version": 1,
              "default_profile": "sample-dev",
              "projects": [{ "path": "/home/sample/work", "profile": "sample-work" }],
              "local_endpoints": [{ "name": "sample-local", "origin": "http://127.0.0.1:11434", "format": "systemone", "model": "sample" }]
            }
            """;

        var config = Read(json);

        Assert.Equal("sample-dev", config.DefaultProfile);
        Assert.Equal([new ProjectMapping("/home/sample/work", "sample-work")], config.Projects);
        Assert.Equal(
            [new LocalEndpoint("sample-local", "http://127.0.0.1:11434", WireFormat.SystemOne, "sample")], config.LocalEndpoints);
    }

    [Fact]
    public void An_empty_object_means_defaults()
    {
        var config = Read("{}");

        Assert.Equal(UserConfig.CurrentSchemaVersion, config.SchemaVersion);
        Assert.Null(config.DefaultProfile);
        Assert.Empty(config.Projects);
        Assert.Empty(config.LocalEndpoints);
    }

    [Theory]
    [InlineData("""{"projects":[{"path":"/home/sample"}]}""")]
    [InlineData("""{"projects":null}""")]
    [InlineData("""{"local_endpoints":[{"name":"sample-local","origin":"http://127.0.0.1:1","format":"sample"}]}""")]
    public void Incomplete_entries_are_rejected(string json)
    {
        Assert.Throws<JsonException>(() => Read(json));
    }

    private static UserConfig Read(string json) =>
        JsonSerializer.Deserialize(json, ContractsJsonContext.Default.UserConfig)!;
}
