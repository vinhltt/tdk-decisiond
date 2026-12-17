using System.Text.Json.Serialization;
using Tdkd.Client.Commands;

namespace Tdkd.Client.Decisions;

/// <summary>
/// Serializer metadata for the JSON an agent writes and reads. An unknown request field is an error, so that a typing mistake
/// is not silently ignored.
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    RespectNullableAnnotations = true)]
[JsonSerializable(typeof(DecisionRequest))]
[JsonSerializable(typeof(DecisionAnswer))]
[JsonSerializable(typeof(ModelList))]
[JsonSerializable(typeof(string))]
internal sealed partial class DecisionJsonContext : JsonSerializerContext;
