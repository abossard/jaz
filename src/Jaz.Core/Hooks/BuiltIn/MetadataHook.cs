using System.Collections.ObjectModel;

namespace Jaz;

public sealed class MetadataHook : Hook
{
    public MetadataHook(IReadOnlyDictionary<string, object?> metadata)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        BlackboardSeed = new ReadOnlyDictionary<string, object?>(
            new Dictionary<string, object?>(metadata, StringComparer.Ordinal));
    }

    public MetadataHook(string key, object? value)
        : this(new Dictionary<string, object?>(StringComparer.Ordinal) { [key] = value })
    {
    }

    public override IReadOnlyDictionary<string, object?> BlackboardSeed { get; }
}
