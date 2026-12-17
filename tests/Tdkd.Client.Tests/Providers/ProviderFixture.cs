using System.Text;
using System.Text.Json.Nodes;

namespace Tdkd.Client.Tests.Providers;

/// <summary>The documented example of one provider; see Fixtures/README.md for the sources.</summary>
internal static class ProviderFixture
{
    public static JsonNode Request(string provider) => JsonNode.Parse(Read(provider, "request.json"))!;

    public static byte[] Response(string provider) => Read(provider, "response.json");

    public static byte[] Bytes(string json) => Encoding.UTF8.GetBytes(json);

    private static byte[] Read(string provider, string file) =>
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Providers", "Fixtures", provider, file));
}
