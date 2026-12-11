using System.Text.Json;
using System.Text.Json.Serialization;

namespace Jaz;

[JsonSourceGenerationOptions(
    JsonSerializerDefaults.Web,
    WriteIndented = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(JazSettings))]
[JsonSerializable(typeof(Dictionary<string, Dictionary<string, string>>), TypeInfoPropertyName = "CredentialsDocument")]
[JsonSerializable(typeof(AtifAgent))]
[JsonSerializable(typeof(AtifTrajectory))]
[JsonSerializable(typeof(AtifTrajectory[]), TypeInfoPropertyName = "AtifTrajectoryArray")]
[JsonSerializable(typeof(AtifStep))]
[JsonSerializable(typeof(AtifMetrics))]
[JsonSerializable(typeof(AtifFinalMetrics))]
[JsonSerializable(typeof(AtifOutcome))]
[JsonSerializable(typeof(AtifExtra))]
internal sealed partial class CoreJsonContext : JsonSerializerContext
{
}
