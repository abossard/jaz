using System.Collections.ObjectModel;

namespace Jaz;

public sealed record JazToolCall
{
    public JazToolCall(string toolName, IReadOnlyDictionary<string, object?>? arguments = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(toolName);
        ToolName = toolName;
        Arguments = new ReadOnlyDictionary<string, object?>(
            arguments is null
                ? new Dictionary<string, object?>(StringComparer.Ordinal)
                : new Dictionary<string, object?>(arguments, StringComparer.Ordinal));
    }

    public string ToolName { get; init; }

    public IReadOnlyDictionary<string, object?> Arguments { get; init; }
}
