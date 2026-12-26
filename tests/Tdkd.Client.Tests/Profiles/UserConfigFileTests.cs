using Tdkd.Client.Profiles;
using Tdkd.Contracts;
using Tdkd.TestSupport;

namespace Tdkd.Client.Tests.Profiles;

public sealed class UserConfigFileTests : IDisposable
{
    private readonly TemporaryDirectory _folder = new();

    public void Dispose() => _folder.Dispose();

    [Fact]
    public void A_missing_file_means_defaults()
    {
        Assert.Null(UserConfigFile.Load(_folder.PathOf("missing", "config.json")).DefaultProfile);
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("""{"schema_version":2}""")]
    [InlineData("""{"projects":[null]}""")]
    [InlineData("""{"projects":[{"path":"relative","profile":"sample-dev"}]}""")]
    [InlineData("""{"projects":[{"path":"~/work","profile":"sample-dev"}]}""")]
    [InlineData("""{"local_endpoints":[null]}""")]
    [InlineData("""{"local_endpoints":[{"name":"sample-local"}]}""")]
    public void An_invalid_file_is_an_error_and_not_a_default(string json)
    {
        var path = _folder.PathOf("config.json");
        File.WriteAllText(path, json);

        var failure = Assert.Throws<ClientException>(() => UserConfigFile.Load(path));

        Assert.Equal(ExitCodes.ProfileInvalid, failure.ExitCode);
        Assert.Contains("config.json", failure.Message);
    }

    [Theory]
    [InlineData("null", "")]
    [InlineData("[null]", "an entry is empty")]
    [InlineData("""[{"profile":"sample-dev"}]""", "")]
    [InlineData("""[{"profile":"sample-dev","models":null}]""", "")]
    [InlineData("""[{"profile":"sample-dev","models":[]}]""", "has 0 models, but it needs 1 to 4")]
    [InlineData("""[{"profile":"sample-dev","models":[{"provider":"a"},{"provider":"b"},{"provider":"c"},{"provider":"d"},{"provider":"e"}]}]""", "has 5 models")]
    [InlineData("""[{"profile":"sample-dev","models":[null]}]""", "in the list of the profile sample-dev, an entry is empty")]
    [InlineData("""[{"profile":"sample-dev","models":[{"model":"sample-model-1"}]}]""", "")]
    [InlineData("""[{"profile":"sample dev","models":[{"provider":"openrouter"}]}]""", "is not a profile name")]
    [InlineData("""[{"profile":"sample-dev","models":[{"provider":"open/router"}]}]""", "is not the name of a provider or endpoint")]
    [InlineData("""[{"profile":"sample-dev","models":[{"provider":""}]}]""", "is not the name of a provider or endpoint")]
    [InlineData("""[{"profile":"sample-dev","models":[{"provider":"openrouter","model":""}]}]""", "is not a model id")]
    [InlineData("""[{"profile":"sample-dev","models":[{"provider":"openrouter","model":"sample model"}]}]""", "is not a model id")]
    [InlineData("""[{"profile":"sample-dev","models":[{"provider":"openrouter"}]},{"profile":"sample-dev","models":[{"provider":"typesafe"}]}]""", "the profile sample-dev has two lists")]
    public void A_list_of_models_with_a_mistake_is_an_error_that_names_it(string order, string problem)
    {
        var path = _folder.PathOf("config.json");
        File.WriteAllText(path, $$"""{"model_order":{{order}}}""");

        var failure = Assert.Throws<ClientException>(() => UserConfigFile.Load(path));

        Assert.Equal(ExitCodes.ProfileInvalid, failure.ExitCode);
        Assert.Contains("config.json", failure.Message);
        Assert.Contains(problem, failure.Message);
        Assert.EndsWith(". Tell the user", failure.Message);
    }

    [Theory]
    [InlineData("""{"rate_limits":null}""", "$.rate_limits")]
    [InlineData("""{"rate_limits":2}""", "$.rate_limits")]
    [InlineData("""{"rate_limits":{"max_parallel":"2"}}""", "$.rate_limits.max_parallel")]
    [InlineData("""{"rate_limits":{"max_parallel":2.5}}""", "$.rate_limits.max_parallel")]
    [InlineData("""{"rate_limits":{"max_parallel":0}}""", "\"rate_limits\": max_parallel is 0, but it needs 1 to 64")]
    [InlineData("""{"rate_limits":{"max_parallel":65}}""", "\"rate_limits\": max_parallel is 65")]
    [InlineData("""{"rate_limits":{"requests_per_minute":-1}}""", "\"rate_limits\": requests_per_minute is -1, but it needs 0 to 100000")]
    [InlineData("""{"rate_limits":{"requests_per_minute":100001}}""", "\"rate_limits\": requests_per_minute is 100001")]
    [InlineData("""{"rate_limits":{"max_parallel":2,"max_parallel":4}}""", "\"rate_limits.max_parallel\": the name appears twice")]
    [InlineData("""{"rate_limits":{},"rate_limits":{}}""", "\"rate_limits\": the name appears twice")]
    [InlineData("""{"providers":null}""", "$.providers")]
    [InlineData("""{"providers":[]}""", "$.providers")]
    [InlineData("""{"providers":{"openrouter":null}}""", "\"providers\": the entry openrouter is empty")]
    [InlineData("""{"providers":{"openrouter":{"rate_limits":null}}}""", "$.providers.openrouter.rate_limits")]
    [InlineData("""{"providers":{"openrouter":{"rate_limits":{"max_parallel":0}}}}""", "\"providers.openrouter.rate_limits\": max_parallel is 0")]
    [InlineData("""{"providers":{"openrouter":{},"openrouter":{}}}""", "\"providers.openrouter\": the name appears twice")]
    [InlineData("""{"providers":{"openrouter":{"note":{"\ud800":1}}}}""", "not valid Unicode")]
    [InlineData("""{"providers":{"open/router":{}}}""", "\"providers\": \"open/router\" is not the name of a provider or endpoint")]
    [InlineData("""{"providers":{"":{}}}""", "is not the name of a provider or endpoint")]
    [InlineData("""{"profiles":null}""", "$.profiles")]
    [InlineData("""{"profiles":{"sample-dev":null}}""", "\"profiles\": the entry sample-dev is empty")]
    [InlineData("""{"profiles":{"sample dev":{}}}""", "\"profiles\": \"sample dev\" is not a profile name")]
    [InlineData("""{"profiles":{"sample-dev":{},"sample-dev":{}}}""", "\"profiles.sample-dev\": the name appears twice")]
    [InlineData("""{"profiles":{"sample-dev":{"providers":null}}}""", "$.profiles.sample-dev.providers")]
    [InlineData("""{"profiles":{"sample-dev":{"providers":{"openrouter":null}}}}""", "\"profiles.sample-dev.providers\": the entry openrouter is empty")]
    [InlineData("""{"profiles":{"sample-dev":{"providers":{"openrouter":{"rate_limits":{"requests_per_minute":-5}}}}}}""", "\"profiles.sample-dev.providers.openrouter.rate_limits\": requests_per_minute is -5")]
    public void Limits_for_batches_with_a_mistake_are_an_error_that_names_the_place(string json, string place)
    {
        var path = _folder.PathOf("config.json");
        File.WriteAllText(path, json);

        var failure = Assert.Throws<ClientException>(() => UserConfigFile.Load(path));

        Assert.Equal(ExitCodes.ProfileInvalid, failure.ExitCode);
        Assert.Contains("config.json", failure.Message);
        Assert.Contains(place, failure.Message);
    }

    [Fact]
    public void A_list_can_name_what_only_the_broker_can_check()
    {
        var path = _folder.PathOf("config.json");
        File.WriteAllText(
            path, """{"model_order":[{"profile":"sample-dev","models":[{"provider":"sample-gone"},{"provider":"openrouter","model":"~a/b:free"}]}]}""");

        Assert.Equal(2, Assert.Single(UserConfigFile.Load(path).ModelOrder).Models.Count);
    }

    [Fact]
    public void A_folder_in_place_of_the_file_is_an_error()
    {
        Assert.Throws<ClientException>(() => UserConfigFile.Load(_folder.Root));
    }
}
