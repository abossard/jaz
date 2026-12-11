using Xunit;

[assembly: Xunit.v3.Parallelization(Mode = Xunit.Sdk.ParallelMode.None)]

namespace Jaz.Tests;

internal static class TestValues
{
    public static JazConfig Config(
        ILlm? llm = null,
        IRepl? repl = null,
        IProtocol? protocol = null) =>
        new(
            llm ?? new MockLlm("return 0;"),
            repl ?? new ProbeRepl(),
            protocol ?? new CodeOnlyProtocol());

    public static ReplInitialization Initialization(
        IReadOnlyDictionary<string, object?>? inputs = null,
        IReadOnlyDictionary<string, object?>? scope = null,
        SubinvokeBinding? subinvoke = null,
        ReplExecutionMode mode = ReplExecutionMode.Asynchronous) =>
        new(
            inputs ?? new Dictionary<string, object?>(),
            scope ?? new Dictionary<string, object?>(),
            subinvoke,
            Guid.NewGuid().ToString("N"),
            replHistoryWithheld: false,
            mode);
}

internal sealed class ProbeRepl : IRepl<ProbeState>
{
    private readonly Queue<Func<ProbeState, string, ValueTask<ExecResult>>> _executions;

    public ProbeRepl()
    {
        _executions = [];
    }

    public ProbeRepl(params Func<ProbeState, string, ValueTask<ExecResult>>[] executions)
    {
        _executions = new Queue<Func<ProbeState, string, ValueTask<ExecResult>>>(executions);
    }

    public ProbeRepl(params ExecResult[] results)
        : this(results.Select<ExecResult, Func<ProbeState, string, ValueTask<ExecResult>>>(
            result => (_, _) => new ValueTask<ExecResult>(result)).ToArray())
    {
    }

    public string Description => "probe REPL";

    public string? HistoryDescription => "probe history";

    public List<ProbeState> States { get; } = [];

    public List<string> ExecutedCode { get; } = [];

    public ProbeState Initialize(ReplInitialization initialization)
    {
        ProbeState state = new(initialization);
        States.Add(state);
        return state;
    }

    public async ValueTask<ExecResult> ExecuteAsync(
        ProbeState state,
        string source,
        string codeId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(state);
        cancellationToken.ThrowIfCancellationRequested();
        ExecutedCode.Add(source);
        if (_executions.Count == 0)
        {
            return new Return(null);
        }

        Func<ProbeState, string, ValueTask<ExecResult>> execution = _executions.Dequeue();
        return await execution(state, source);
    }

    public IReadOnlyDictionary<string, object?> GetNamespace(ProbeState state) =>
        new Dictionary<string, object?>(state.Namespace, StringComparer.Ordinal);

    public void AddToNamespace(
        ProbeState state,
        IReadOnlyDictionary<string, object?> entries)
    {
        foreach (KeyValuePair<string, object?> entry in entries)
        {
            state.Namespace[entry.Key] = entry.Value;
        }
    }

    public void DropFromNamespace(
        ProbeState state,
        IEnumerable<string> names,
        IEnumerable<string>? allowMissing = null)
    {
        HashSet<string> permitted = allowMissing?.ToHashSet(StringComparer.Ordinal) ?? [];
        foreach (string name in names)
        {
            if (!state.Namespace.Remove(name) && !permitted.Contains(name))
            {
                throw new MissingDropTargetException($"The namespace has no binding named '{name}'.");
            }
        }
    }

    public void UpdateHistory(
        ProbeState state,
        LlmResponse response,
        ExecResult result) =>
        state.History.Add(new ReplHistoryEntry(response, Render(result)));

    private static string Render(ExecResult result) =>
        result is Continue continued ? continued.Output : string.Empty;
}

internal sealed class ProbeState
{
    public ProbeState(ReplInitialization initialization)
    {
        Initialization = initialization;
        Namespace = new Dictionary<string, object?>(
            initialization.Scope.Concat(initialization.Inputs)
                .ToDictionary(
                    static pair => pair.Key,
                    static pair => pair.Value,
                    StringComparer.Ordinal),
            StringComparer.Ordinal);
    }

    public ReplInitialization Initialization { get; }

    public Dictionary<string, object?> Namespace { get; }

    public List<ReplHistoryEntry> History { get; } = [];
}

internal sealed class ObservingHook : Hook
{
    private readonly Func<HookEvent, IEnumerable<HookEffect>>? _effects;

    public ObservingHook(Func<HookEvent, IEnumerable<HookEffect>>? effects = null)
    {
        _effects = effects;
    }

    public List<HookEvent> Events { get; } = [];

    public override IEnumerable<HookEffect> OnAny(HookEvent @event)
    {
        Events.Add(@event);
        return _effects?.Invoke(@event) ?? [];
    }
}

internal sealed class TestDirectory : IDisposable
{
    private TestDirectory(string path) => Path = path;

    public string Path { get; }

    public static TestDirectory Create()
    {
        string root = System.IO.Path.Combine(
            AppContext.BaseDirectory,
            ".jaz-test-artifacts",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return new TestDirectory(root);
    }

    public string File(string name) => System.IO.Path.Combine(Path, name);

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

internal sealed class EnvironmentVariableScope : IDisposable
{
    private readonly (string Name, string? Value)[] _values;

    public EnvironmentVariableScope(params (string Name, string? Value)[] values)
    {
        _values = values.Select(pair =>
        {
            string? prior = Environment.GetEnvironmentVariable(pair.Name);
            Environment.SetEnvironmentVariable(pair.Name, pair.Value);
            return (pair.Name, prior);
        }).ToArray();
    }

    public void Dispose()
    {
        foreach ((string name, string? value) in _values)
        {
            Environment.SetEnvironmentVariable(name, value);
        }
    }
}
