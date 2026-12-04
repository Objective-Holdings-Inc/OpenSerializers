using System.Text.Json.Serialization;
using OpenSerializers.Json;

namespace Sample.Contracts;

[OpenJsonSerializerContext]
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
)]
public partial class SampleContractsJsonSerializerContext : JsonSerializerContext;
