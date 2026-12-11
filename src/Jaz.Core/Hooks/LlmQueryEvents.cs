namespace Jaz;

public sealed record LlmQueryEnter : HookEvent
{
    private IReadOnlyList<JazMessage> _messages = Array.Empty<JazMessage>();

    public IReadOnlyList<JazMessage> Messages
    {
        get => _messages;
        init => _messages = Array.AsReadOnly((value ?? throw new ArgumentNullException(nameof(value))).ToArray());
    }

    public int Iteration { get; init; }
}

public sealed record LlmQuerySend : HookEvent
{
    private IReadOnlyList<JazMessage> _messages = Array.Empty<JazMessage>();

    public IReadOnlyList<JazMessage> Messages
    {
        get => _messages;
        init => _messages = Array.AsReadOnly((value ?? throw new ArgumentNullException(nameof(value))).ToArray());
    }

    public int Iteration { get; init; }

    public ResolvedMessageEdits MessageEdits { get; init; } = ResolvedMessageEdits.Empty;
}

public sealed record LlmQueryComplete : HookEvent
{
    public LlmResponse Response { get; init; } = null!;

    public int Iteration { get; init; }
}

public sealed record LlmQueryRetry : HookEvent
{
    public Exception Exception { get; init; } = null!;

    public LlmFailureKind FailureKind { get; init; }

    public int Attempt { get; init; }

    public TimeSpan Delay { get; init; }

    public int Iteration { get; init; }
}

public sealed record LlmQueryExit : HookEvent
{
    public SpanOutcome Outcome { get; init; } = null!;

    public int Iteration { get; init; }
}
