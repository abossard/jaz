using System.Collections.ObjectModel;

namespace Jaz;

public sealed record ProtocolInitialContext
{
    public ProtocolInitialContext(
        IReadOnlyDictionary<string, object?> inputs,
        IReadOnlyDictionary<string, object?> scope,
        string replDescription,
        string? historyDescription = null,
        SubinvokeBinding? subinvoke = null,
        ReplExecutionMode executionMode = ReplExecutionMode.Synchronous)
    {
        Inputs = new ReadOnlyDictionary<string, object?>(
            new Dictionary<string, object?>(inputs ?? throw new ArgumentNullException(nameof(inputs)), StringComparer.Ordinal));
        Scope = new ReadOnlyDictionary<string, object?>(
            new Dictionary<string, object?>(scope ?? throw new ArgumentNullException(nameof(scope)), StringComparer.Ordinal));
        ArgumentException.ThrowIfNullOrWhiteSpace(replDescription);
        ReplDescription = replDescription;
        HistoryDescription = historyDescription;
        Subinvoke = subinvoke;
        ExecutionMode = executionMode;
    }

    public IReadOnlyDictionary<string, object?> Inputs { get; init; }

    public IReadOnlyDictionary<string, object?> Scope { get; init; }

    public string ReplDescription { get; init; }

    public string? HistoryDescription { get; init; }

    public SubinvokeBinding? Subinvoke { get; init; }

    public ReplExecutionMode ExecutionMode { get; init; }
}
