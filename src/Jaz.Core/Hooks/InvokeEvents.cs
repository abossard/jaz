namespace Jaz;

public sealed record InvokeEnter : HookEvent
{
    private IReadOnlyDictionary<string, object?> _inputs =
        new System.Collections.ObjectModel.ReadOnlyDictionary<string, object?>(
            new Dictionary<string, object?>(StringComparer.Ordinal));

    public string? ParentInvokeId { get; init; }

    public int? ParentReplIteration { get; init; }

    public IReadOnlyDictionary<string, object?> Inputs
    {
        get => _inputs;
        init => _inputs = new System.Collections.ObjectModel.ReadOnlyDictionary<string, object?>(
            new Dictionary<string, object?>(value, StringComparer.Ordinal));
    }
}

public sealed record InvokeSend : HookEvent
{
    private IReadOnlyDictionary<string, object?> _inputs =
        new System.Collections.ObjectModel.ReadOnlyDictionary<string, object?>(
            new Dictionary<string, object?>(StringComparer.Ordinal));

    public IReadOnlyDictionary<string, object?> Inputs
    {
        get => _inputs;
        init => _inputs = new System.Collections.ObjectModel.ReadOnlyDictionary<string, object?>(
            new Dictionary<string, object?>(value, StringComparer.Ordinal));
    }

    public ResolvedInputEdits InputEdits { get; init; } = ResolvedInputEdits.Empty;

    public bool RecursionDisabled { get; init; }

    public bool ReplHistoryWithheld { get; init; }
}

public sealed record InvokeComplete : HookEvent
{
    public TerminalExecResult Result { get; init; } = null!;
}

public sealed record InvokeExit : HookEvent
{
    public SpanOutcome Outcome { get; init; } = null!;
}
