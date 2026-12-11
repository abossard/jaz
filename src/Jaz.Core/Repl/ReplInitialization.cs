using System.Collections.ObjectModel;

namespace Jaz;

public sealed record ReplInitialization
{
    public ReplInitialization(
        IReadOnlyDictionary<string, object?> inputs,
        IReadOnlyDictionary<string, object?> scope,
        SubinvokeBinding? subinvoke,
        string sessionId,
        bool replHistoryWithheld,
        ReplExecutionMode executionMode)
    {
        Inputs = new ReadOnlyDictionary<string, object?>(
            new Dictionary<string, object?>(inputs ?? throw new ArgumentNullException(nameof(inputs)), StringComparer.Ordinal));
        Scope = new ReadOnlyDictionary<string, object?>(
            new Dictionary<string, object?>(scope ?? throw new ArgumentNullException(nameof(scope)), StringComparer.Ordinal));
        Subinvoke = subinvoke;
        SessionId = sessionId ?? throw new ArgumentNullException(nameof(sessionId));
        ReplHistoryWithheld = replHistoryWithheld;
        ExecutionMode = executionMode;
    }

    public IReadOnlyDictionary<string, object?> Inputs { get; init; }

    public IReadOnlyDictionary<string, object?> Scope { get; init; }

    public SubinvokeBinding? Subinvoke { get; init; }

    public string SessionId { get; init; }

    public bool ReplHistoryWithheld { get; init; }

    public ReplExecutionMode ExecutionMode { get; init; }
}
