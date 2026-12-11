namespace Jaz;

public abstract record HookEvent
{
    private IReadOnlyDictionary<string, object?> _scope =
        new System.Collections.ObjectModel.ReadOnlyDictionary<string, object?>(
            new Dictionary<string, object?>(StringComparer.Ordinal));
    private IReadOnlyList<Hook> _hooks = Array.Empty<Hook>();
    private IReadOnlyDictionary<string, object?> _blackboard =
        new System.Collections.ObjectModel.ReadOnlyDictionary<string, object?>(
            new Dictionary<string, object?>(StringComparer.Ordinal));

    public JazConfig Config { get; init; } = null!;

    public string InvokeId { get; init; } = string.Empty;

    public int Depth { get; init; }

    public IReadOnlyDictionary<string, object?> Scope
    {
        get => _scope;
        init => _scope = new System.Collections.ObjectModel.ReadOnlyDictionary<string, object?>(
            new Dictionary<string, object?>(value, StringComparer.Ordinal));
    }

    public IReadOnlyList<Hook> Hooks
    {
        get => _hooks;
        init => _hooks = Array.AsReadOnly((value ?? throw new ArgumentNullException(nameof(value))).ToArray());
    }

    public IReadOnlyDictionary<string, object?> Blackboard
    {
        get => _blackboard;
        init => _blackboard = new System.Collections.ObjectModel.ReadOnlyDictionary<string, object?>(
            new Dictionary<string, object?>(value, StringComparer.Ordinal));
    }

    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.UtcNow;
}
