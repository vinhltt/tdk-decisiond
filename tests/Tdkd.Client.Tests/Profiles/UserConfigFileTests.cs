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
