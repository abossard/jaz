using System.Text.Json;
using System.Text.Json.Serialization;

namespace Jaz;

[JsonSourceGenerationOptions(
    JsonSerializerDefaults.Web,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(CliSessionRecord))]
internal sealed partial class CliJsonContext : JsonSerializerContext
{
}
