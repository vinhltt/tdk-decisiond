using System.Text.Json;
using Tdkd.Contracts.Upstream;

namespace Tdkd.Contracts.Tests.Upstream;

public class WireFormatTests
{
    public static TheoryData<WireFormat> Formats => [.. Enum.GetValues<WireFormat>()];

    [Theory]
    [MemberData(nameof(Formats))]
    public void Command_line_name_equals_json_name(WireFormat format)
    {
        var name = WireFormats.NameOf(format);

        Assert.Equal($"\"{name}\"", JsonSerializer.Serialize(format, ContractsJsonContext.Default.WireFormat));
        Assert.True(WireFormats.TryParse(name, out var parsed));
        Assert.Equal(format, parsed);
    }

    [Theory]
    [InlineData("")]
    [InlineData("SystemOne")]
    [InlineData("sample")]
    public void Unknown_names_are_refused(string name)
    {
        Assert.False(WireFormats.TryParse(name, out _));
    }

    [Theory]
    [InlineData(WireFormat.SystemOne, "/v1/systemone")]
    [InlineData(WireFormat.OpenAiDecisions, "/v1/decisions")]
    [InlineData(WireFormat.GeminiDecisions, "/v1beta/decisions")]
    public void A_declared_endpoint_opens_the_decision_route_of_its_format(WireFormat format, string path)
    {
        Assert.Contains(new RouteTemplate("POST", path), WireFormats.EndpointRoutes(format));
        Assert.All(WireFormats.EndpointRoutes(format), route => Assert.False(route.NeedsAccountId));
    }

    [Theory]
    [InlineData("Authorization", "Bearer")]
    [InlineData("authorization", "Bearer")]
    [InlineData("x-api-key", null)]
    public void Only_the_standard_header_gets_the_bearer_scheme(string header, string? scheme)
    {
        Assert.Equal(scheme, AuthHeader.FromName(header).Scheme);
    }

    [Theory]
    [InlineData("typesafe", true)]
    [InlineData("OpenAI", true)]
    [InlineData("sample-endpoint", false)]
    public void Built_in_provider_names_are_reserved_in_any_case(string name, bool isBuiltIn)
    {
        Assert.Equal(isBuiltIn, ProviderNames.IsBuiltIn(name));
    }
}
