using Tdkd.Contracts.Configuration;

namespace Tdkd.Contracts.Tests.Configuration;

public class ModelIdTests
{
    [Theory]
    [InlineData("sample")]
    [InlineData("sample/model-1.1:free")]
    [InlineData("@cf/sample/model-2")]
    [InlineData("~sample/model-latest")]
    public void The_spellings_of_the_providers_are_valid(string id) => Assert.True(ModelId.IsValid(id));

    [Theory]
    [InlineData("")]
    [InlineData("sample model")]
    [InlineData("sample\n")]
    [InlineData("mẫu")]
    public void Text_that_no_id_contains_is_not_valid(string id) => Assert.False(ModelId.IsValid(id));

    [Fact]
    public void An_id_has_a_limited_length()
    {
        Assert.True(ModelId.IsValid(new string('a', ModelId.MaxLength)));
        Assert.False(ModelId.IsValid(new string('a', ModelId.MaxLength + 1)));
    }
}
