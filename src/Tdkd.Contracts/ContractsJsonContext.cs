using System.Text.Json.Serialization;
using Tdkd.Contracts.Configuration;
using Tdkd.Contracts.Protocol;

namespace Tdkd.Contracts;

/// <summary>Serializer metadata for the socket protocol and the user configuration file.</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    RespectNullableAnnotations = true)]
[JsonSerializable(typeof(BrokerError))]
[JsonSerializable(typeof(BrokerStatus))]
[JsonSerializable(typeof(UserConfig))]
[JsonSerializable(typeof(RateLimits))]
public sealed partial class ContractsJsonContext : JsonSerializerContext;
