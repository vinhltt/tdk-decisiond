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

    [Fact]
    public void A_folder_in_place_of_the_file_is_an_error()
    {
        Assert.Throws<ClientException>(() => UserConfigFile.Load(_folder.Root));
    }
}
