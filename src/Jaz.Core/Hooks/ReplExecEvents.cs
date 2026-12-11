namespace Jaz;

public sealed record ReplExecEnter : HookEvent
{
    private IReadOnlyDictionary<string, object?> _namespace =
        new System.Collections.ObjectModel.ReadOnlyDictionary<string, object?>(
            new Dictionary<string, object?>(StringComparer.Ordinal));

    public int Iteration { get; init; }

    public string Code { get; init; } = string.Empty;

    public IReadOnlyDictionary<string, object?> Namespace
    {
        get => _namespace;
        init => _namespace = new System.Collections.ObjectModel.ReadOnlyDictionary<string, object?>(
            new Dictionary<string, object?>(value, StringComparer.Ordinal));
    }
}

public sealed record ReplExecSend : HookEvent
{
    private IReadOnlyDictionary<string, object?> _namespace =
        new System.Collections.ObjectModel.ReadOnlyDictionary<string, object?>(
            new Dictionary<string, object?>(StringComparer.Ordinal));

    public int Iteration { get; init; }

    public string Code { get; init; } = string.Empty;

    public IReadOnlyDictionary<string, object?> Namespace
    {
        get => _namespace;
        init => _namespace = new System.Collections.ObjectModel.ReadOnlyDictionary<string, object?>(
            new Dictionary<string, object?>(value, StringComparer.Ordinal));
    }

    public ResolvedCodeEdits CodeEdits { get; init; } = ResolvedCodeEdits.Empty;

    public ResolvedNamespaceEdits NamespaceEdits { get; init; } = ResolvedNamespaceEdits.Empty;
}

public sealed record ReplExecComplete : HookEvent
{
    public int Iteration { get; init; }

    public ExecResult ExecResult { get; init; } = null!;
}

public sealed record ReplExecExit : HookEvent
{
    public int Iteration { get; init; }

    public SpanOutcome Outcome { get; init; } = null!;
}
