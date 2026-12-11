namespace Jaz;

public sealed record InvokeRequest
{
    public InvokeRequest(
        IReadOnlyDictionary<string, object?>? inputs = null,
        JazThread? thread = null,
        IReadOnlyList<Hook>? localHooks = null,
        ConfigOverride? configOverride = null,
        IReadOnlyDictionary<string, object?>? metadata = null)
    {
        Inputs = new System.Collections.ObjectModel.ReadOnlyDictionary<string, object?>(
            inputs is null
                ? new Dictionary<string, object?>(StringComparer.Ordinal)
                : new Dictionary<string, object?>(inputs, StringComparer.Ordinal));
        Thread = thread;
        LocalHooks = Array.AsReadOnly((localHooks ?? Array.Empty<Hook>()).ToArray());
        ConfigOverride = configOverride;
        Metadata = new System.Collections.ObjectModel.ReadOnlyDictionary<string, object?>(
            metadata is null
                ? new Dictionary<string, object?>(StringComparer.Ordinal)
                : new Dictionary<string, object?>(metadata, StringComparer.Ordinal));
    }

    public IReadOnlyDictionary<string, object?> Inputs { get; init; }

    public JazThread? Thread { get; init; }

    public IReadOnlyList<Hook> LocalHooks { get; init; }

    public ConfigOverride? ConfigOverride { get; init; }

    public IReadOnlyDictionary<string, object?> Metadata { get; init; }
}
