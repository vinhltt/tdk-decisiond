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
        Assert.Empty(config.ModelOrder);
    }

    [Fact]
    public void Reads_the_models_of_a_profile_in_their_order()
    {
        var config = Read(
            """{"model_order":[{"profile":"sample-dev","models":[{"provider":"openrouter","model":"sample/one"},{"provider":"sample-gw"}]}]}""");

        var order = Assert.Single(config.ModelOrder);
        Assert.Equal("sample-dev", order.Profile);
        Assert.Equal([new ModelChoice("openrouter", "sample/one"), new ModelChoice("sample-gw")], order.Models);
    }

    [Theory]
    [InlineData("""{"projects":[{"path":"/home/sample"}]}""")]
    [InlineData("""{"projects":null}""")]
    [InlineData("""{"local_endpoints":[{"name":"sample-local","origin":"http://127.0.0.1:1","format":"sample"}]}""")]
    [InlineData("""{"model_order":null}""")]
    [InlineData("""{"model_order":[{"profile":"sample-dev"}]}""")]
    [InlineData("""{"model_order":[{"profile":"sample-dev","models":null}]}""")]
    [InlineData("""{"model_order":[{"profile":"sample-dev","models":[{"model":"sample"}]}]}""")]
    public void Incomplete_entries_are_rejected(string json)
    {
        Assert.Throws<JsonException>(() => Read(json));
    }

    private static UserConfig Read(string json) =>
        JsonSerializer.Deserialize(json, ContractsJsonContext.Default.UserConfig)!;
}
