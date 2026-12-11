using System.Text.Json;
using System.Text.Json.Serialization;

namespace Jaz;

[JsonSourceGenerationOptions(
    JsonSerializerDefaults.Web,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(StdioIncomingMessage))]
[JsonSerializable(typeof(StdioResponse))]
[JsonSerializable(typeof(StdioError))]
[JsonSerializable(typeof(StdioHostRequest))]
[JsonSerializable(typeof(TraceMessage))]
[JsonSerializable(typeof(LmCompleteParams))]
[JsonSerializable(typeof(LmCompleteResult))]
[JsonSerializable(typeof(JazTraceEvent))]
[JsonSerializable(typeof(InitializeParams))]
[JsonSerializable(typeof(InitializeResult))]
[JsonSerializable(typeof(ConfigureParams))]
[JsonSerializable(typeof(ConfigureResult))]
[JsonSerializable(typeof(ExecuteCSharpParams))]
[JsonSerializable(typeof(ExecuteCSharpResult))]
[JsonSerializable(typeof(InvokeAgentParams))]
[JsonSerializable(typeof(InvokeAgentResult))]
[JsonSerializable(typeof(CancelParams))]
[JsonSerializable(typeof(CancelResult))]
[JsonSerializable(typeof(ListVarsParams))]
[JsonSerializable(typeof(ListVarsResult))]
[JsonSerializable(typeof(VariableSummary))]
[JsonSerializable(typeof(InspectVarParams))]
[JsonSerializable(typeof(InspectVarResult))]
[JsonSerializable(typeof(ClearConversationResult))]
[JsonSerializable(typeof(ResetVarsResult))]
[JsonSerializable(typeof(ModelDescriptor))]
[JsonSerializable(typeof(ListModelsResult))]
[JsonSerializable(typeof(LoadTraceParams))]
[JsonSerializable(typeof(LoadTraceResult))]
[JsonSerializable(typeof(ShutdownResult))]
[JsonSerializable(typeof(AtifDocumentDto))]
[JsonSerializable(typeof(AtifDocumentDto[]), TypeInfoPropertyName = "AtifDocumentDtoArray")]
internal sealed partial class StdioJsonContext : JsonSerializerContext
{
}
