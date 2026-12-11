using System.Text.Json;

namespace Jaz;

public sealed record MessageSidecar
{
    public MessageSidecar(
        string? invokeId = null,
        int? iteration = null,
        int? stepId = null,
        IReadOnlyDictionary<string, JsonElement>? data = null)
    {
        InvokeId = invokeId;
        Iteration = iteration;
        StepId = stepId;
        Data = data is null
            ? new System.Collections.ObjectModel.ReadOnlyDictionary<string, JsonElement>(
                new Dictionary<string, JsonElement>(StringComparer.Ordinal))
            : new System.Collections.ObjectModel.ReadOnlyDictionary<string, JsonElement>(
                data.ToDictionary(static pair => pair.Key, static pair => pair.Value.Clone(), StringComparer.Ordinal));
    }

    public string? InvokeId { get; init; }

    public int? Iteration { get; init; }

    public int? StepId { get; init; }

    public IReadOnlyDictionary<string, JsonElement> Data { get; init; }
}
