namespace Jaz;

internal sealed class SharedCSharpRepl : IRepl<CSharpReplState>
{
    private static readonly HashSet<string> FrameworkBindings = new(StringComparer.Ordinal)
    {
        "gather",
        "__history__",
        "_"
    };

    private readonly CSharpRepl _inner;
    private readonly CSharpRepl _userInner;
    private readonly CSharpReplState _state;
    private readonly HashSet<string> _invokeBindings = new(StringComparer.Ordinal);

    public SharedCSharpRepl(CSharpReplOptions? options = null, string? sessionId = null)
    {
        CSharpReplOptions effective = (options ?? new CSharpReplOptions
        {
            ExecutionTimeout = TimeSpan.FromMinutes(10)
        }) with
        {
            TolerateMarkupAndProse = true
        };
        _inner = new CSharpRepl(effective with { EchoLastExpression = true });
        _userInner = new CSharpRepl(effective with
        {
            RejectFinishOnPrintedOutput = false
        });
        _state = _inner.Initialize(new ReplInitialization(
            new Dictionary<string, object?>(),
            new Dictionary<string, object?>(),
            null,
            sessionId ?? Guid.NewGuid().ToString("N"),
            replHistoryWithheld: false,
            ReplExecutionMode.Asynchronous));
    }

    public CSharpReplState State => _state;

    public string Description => _inner.Description;

    public string? HistoryDescription => _inner.HistoryDescription;

    public CSharpReplState Initialize(ReplInitialization initialization)
    {
        ArgumentNullException.ThrowIfNull(initialization);
        if (AgentExecutionContext.IsAgentCode)
        {
            return _inner.Initialize(initialization);
        }

        Dictionary<string, object?> entries = new(
            initialization.Scope,
            StringComparer.Ordinal);
        foreach (KeyValuePair<string, object?> input in initialization.Inputs)
        {
            entries[input.Key] = input.Value;
            _invokeBindings.Add(input.Key);
        }

        if (initialization.Subinvoke is not null)
        {
            entries[initialization.Subinvoke.Name] = initialization.Subinvoke;
            _invokeBindings.Add(initialization.Subinvoke.Name);
        }

        _inner.AddToNamespace(_state, entries);
        return _state;
    }

    public ValueTask<ExecResult> ExecuteAsync(
        CSharpReplState state,
        string source,
        string codeId,
        CancellationToken cancellationToken = default) =>
        _inner.ExecuteAsync(state, source, codeId, cancellationToken);

    public ValueTask<(ExecResult Result, string Output)> ExecuteUserAsync(
        string source,
        string codeId,
        CancellationToken cancellationToken = default) =>
        _userInner.ExecuteCapturingOutputAsync(_state, source, codeId, cancellationToken);

    public IReadOnlyDictionary<string, object?> GetNamespace(CSharpReplState state) =>
        _inner.GetNamespace(state);

    public void AddToNamespace(
        CSharpReplState state,
        IReadOnlyDictionary<string, object?> entries) =>
        _inner.AddToNamespace(state, entries);

    public void DropFromNamespace(
        CSharpReplState state,
        IEnumerable<string> names,
        IEnumerable<string>? allowMissing = null) =>
        _inner.DropFromNamespace(state, names, allowMissing);

    public void UpdateHistory(
        CSharpReplState state,
        LlmResponse response,
        ExecResult result) =>
        _inner.UpdateHistory(state, response, result);

    public int ClearConversation()
    {
        string[] agentBindings = _inner.GetNamespace(_state).Keys
            .Where(name => IsAgentBinding(name) || _invokeBindings.Contains(name))
            .ToArray();
        _inner.DropFromNamespace(_state, agentBindings, agentBindings);
        _inner.AddToNamespace(_state, new Dictionary<string, object?> { ["_"] = null });
        _state.ClearHistory();
        _invokeBindings.Clear();

        return _inner.GetNamespace(_state).Keys.Count(
            static name => !FrameworkBindings.Contains(name) && !IsAgentBinding(name));
    }

    public int ResetVariables()
    {
        string[] allKeys = _inner.GetNamespace(_state).Keys.ToArray();
        int clearedUserCount = allKeys.Count(
            static name => !FrameworkBindings.Contains(name) && !IsAgentBinding(name));
        string[] nonFramework = allKeys
            .Where(static name => !FrameworkBindings.Contains(name))
            .ToArray();
        _inner.DropFromNamespace(_state, nonFramework, nonFramework);
        _inner.AddToNamespace(_state, new Dictionary<string, object?> { ["_"] = null });
        _state.ClearHistory();
        _invokeBindings.Clear();

        return clearedUserCount;
    }

    private static bool IsAgentBinding(string name) =>
        name is "prompt" or "invoke" or "ainvoke" ||
        name.StartsWith("__jaz_", StringComparison.Ordinal);
}
