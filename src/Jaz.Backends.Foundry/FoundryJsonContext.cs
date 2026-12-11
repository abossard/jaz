using System.Text.Json;
using System.Text.Json.Serialization;

namespace Jaz;

[JsonSourceGenerationOptions(
    JsonSerializerDefaults.Web,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    GenerationMode = JsonSourceGenerationMode.Metadata | JsonSourceGenerationMode.Serialization)]
[JsonSerializable(typeof(FoundryChatRequest))]
[JsonSerializable(typeof(FoundryChatMessage[]))]
[JsonSerializable(typeof(FoundryChatResponse))]
[JsonSerializable(typeof(FoundryChatChoice[]))]
[JsonSerializable(typeof(FoundryUsage))]
[JsonSerializable(typeof(FoundryErrorEnvelope))]
[JsonSerializable(typeof(FoundryProviderError))]
[JsonSerializable(typeof(FoundryToolCall[]))]
[JsonSerializable(typeof(FoundryModelList))]
[JsonSerializable(typeof(FoundryModel[]))]
[JsonSerializable(typeof(JsonElement), TypeInfoPropertyName = "JsonElement")]
[JsonSerializable(typeof(string), TypeInfoPropertyName = "String")]
[JsonSerializable(typeof(long), TypeInfoPropertyName = "Int64")]
internal sealed partial class FoundryJsonContext : JsonSerializerContext
{
}
