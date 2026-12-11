using System.Collections.Concurrent;
using System.Text.Json.Serialization;

namespace Jaz;

internal sealed record AtifAgent(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("version")] string Version,
    [property: JsonPropertyName("model_name")] string? ModelName);

internal sealed record AtifMetrics(
    [property: JsonPropertyName("prompt_tokens")] long? PromptTokens,
    [property: JsonPropertyName("completion_tokens")] long? CompletionTokens,
    [property: JsonPropertyName("cached_tokens")] long? CachedTokens,
    [property: JsonPropertyName("cost_usd")] decimal? CostUsd);

internal sealed record AtifFinalMetrics(
    [property: JsonPropertyName("total_prompt_tokens")] long TotalPromptTokens,
    [property: JsonPropertyName("total_completion_tokens")] long TotalCompletionTokens,
    [property: JsonPropertyName("total_cached_tokens")] long TotalCachedTokens,
    [property: JsonPropertyName("total_cost_usd")] decimal TotalCostUsd,
    [property: JsonPropertyName("total_steps")] int TotalSteps);

internal sealed record AtifOutcome(
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("result")] string? Result,
    [property: JsonPropertyName("exception")] string? Exception);

internal sealed record AtifExtra(
    [property: JsonPropertyName("writer_records")] IReadOnlyList<string> WriterRecords,
    [property: JsonPropertyName("depth")] int Depth,
    [property: JsonPropertyName("parent_repl_iteration")] int? ParentReplIteration,
    [property: JsonPropertyName("inputs")] IReadOnlyDictionary<string, string> Inputs,
    [property: JsonPropertyName("scope")] IReadOnlyDictionary<string, string> Scope,
    [property: JsonPropertyName("recursion_disabled")] bool RecursionDisabled,
    [property: JsonPropertyName("repl_history_withheld")] bool ReplHistoryWithheld,
    [property: JsonPropertyName("outcome")] AtifOutcome? Outcome);

internal sealed record AtifStep(
    [property: JsonPropertyName("step_id")] int StepId,
    [property: JsonPropertyName("timestamp")] DateTimeOffset Timestamp,
    [property: JsonPropertyName("source")] string Source,
    [property: JsonPropertyName("message")] string? Message,
    [property: JsonPropertyName("llm_call_count")] int LlmCallCount,
    [property: JsonPropertyName("metrics")] AtifMetrics? Metrics);

internal sealed record AtifTrajectory(
    [property: JsonPropertyName("schema_version")] string SchemaVersion,
    [property: JsonPropertyName("trajectory_id")] string? TrajectoryId,
    [property: JsonPropertyName("agent")] AtifAgent Agent,
    [property: JsonPropertyName("steps")] IReadOnlyList<AtifStep> Steps,
    [property: JsonPropertyName("final_metrics")] AtifFinalMetrics FinalMetrics,
    [property: JsonPropertyName("notes")] string Notes,
    [property: JsonPropertyName("subagent_trajectories")] IReadOnlyList<AtifTrajectory> SubagentTrajectories,
    [property: JsonPropertyName("extra")] AtifExtra Extra);

public sealed class TrajectoryRecorder : Hook
{
    private const string Notes =
        "total_steps is the number of REPL iterations (think-act-observe cycles), not the number of messages in steps. Each REPL iteration corresponds to one LLM call.";
    private static readonly string[] WriterRecords =
        ["invoke", "llm_query", "repl_exec", "outcome"];

    private readonly string? _path;
    private readonly ConcurrentDictionary<string, InvocationState> _invocations = new(StringComparer.Ordinal);
    private readonly ConcurrentBag<InvocationState> _roots = [];
    private readonly object _flushSync = new();
    private bool _flushed;

    public TrajectoryRecorder(string? path = null)
    {
        _path = path is null ? null : Path.GetFullPath(path);
    }

    public override void Setup()
    {
        lock (_flushSync)
        {
            _flushed = false;
            _invocations.Clear();
            _roots.Clear();
        }
    }

    public override void Teardown(Exception? exception) => Flush();

    public override IEnumerable<HookEffect> OnAny(HookEvent @event)
    {
        InvocationState state = _invocations.GetOrAdd(
            @event.InvokeId,
            id =>
            {
                InvocationState created = new(id, @event.Depth, @event.Config.Llm.ModelInfo.Name);
                if (_invocations.TryGetValue((@event as InvokeEnter)?.ParentInvokeId ?? string.Empty, out InvocationState? parent))
                {
                    parent.AddChild(created);
                }
                else
                {
                    _roots.Add(created);
                }

                return created;
            });
        state.Observe(@event);
        return Array.Empty<HookEffect>();
    }

    public IReadOnlyList<System.Text.Json.JsonElement> GetTrajectories()
    {
        List<System.Text.Json.JsonElement> documents = [];
        foreach (AtifTrajectory trajectory in BuildRoots())
        {
            byte[] bytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(
                trajectory,
                CoreJsonContext.Default.AtifTrajectory);
            using System.Text.Json.JsonDocument document = System.Text.Json.JsonDocument.Parse(bytes);
            documents.Add(document.RootElement.Clone());
        }

        return documents.AsReadOnly();
    }

    public void Flush()
    {
        lock (_flushSync)
        {
            if (_flushed)
            {
                return;
            }

            _flushed = true;
            if (_path is null)
            {
                return;
            }

            AtifTrajectory[] roots = BuildRoots();
            byte[] bytes = roots.Length == 1
                ? System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(
                    roots[0],
                    CoreJsonContext.Default.AtifTrajectory)
                : System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(
                    roots,
                    CoreJsonContext.Default.AtifTrajectoryArray);
            SecureJsonFile.WriteAtomic(_path, bytes, ownerOnly: false);
        }
    }

    private AtifTrajectory[] BuildRoots() =>
        _roots
            .Select(static state => state.ToTrajectory())
            .OrderBy(static trajectory => trajectory.TrajectoryId, StringComparer.Ordinal)
            .ToArray();

    private sealed class InvocationState(string invokeId, int depth, string? modelName)
    {
        private readonly object _sync = new();
        private readonly List<AtifStep> _steps = [];
        private readonly List<InvocationState> _children = [];
        private readonly HashSet<string> _emittedMessages = new(StringComparer.Ordinal);
        private int _iterationCount;
        private int _stepId;
        private long _promptTokens;
        private long _completionTokens;
        private long _cachedTokens;
        private decimal _costUsd;
        private string? _parentInvokeId;
        private int? _parentIteration;
        private bool _recursionDisabled;
        private bool _historyWithheld;
        private Dictionary<string, string> _inputs = new(StringComparer.Ordinal);
        private Dictionary<string, string> _scope = new(StringComparer.Ordinal);
        private AtifOutcome? _outcome;

        public void Observe(HookEvent @event)
        {
            lock (_sync)
            {
                switch (@event)
                {
                    case InvokeEnter enter:
                        _parentInvokeId = enter.ParentInvokeId;
                        _parentIteration = enter.ParentReplIteration;
                        _scope = Render(enter.Scope);
                        break;
                    case InvokeSend send:
                        _inputs = Render(send.Inputs);
                        _recursionDisabled = send.RecursionDisabled;
                        _historyWithheld = send.ReplHistoryWithheld;
                        break;
                    case LlmQueryEnter query:
                        foreach (JazMessage message in query.Messages)
                        {
                            AddMessage(message, query.Timestamp);
                        }

                        break;
                    case LlmQueryExit { Outcome: Completed<LlmResponse> completed } exit:
                        _iterationCount = Math.Max(_iterationCount, exit.Iteration + 1);
                        _promptTokens += completed.Result.PromptTokens ?? 0;
                        _completionTokens += completed.Result.CompletionTokens ?? 0;
                        _cachedTokens += completed.Result.CachedTokens ?? 0;
                        _costUsd += completed.Result.CostUsd ?? 0m;
                        _steps.Add(new AtifStep(
                            _stepId++,
                            exit.Timestamp,
                            "agent",
                            completed.Result.Content,
                            1,
                            new AtifMetrics(
                                completed.Result.PromptTokens,
                                completed.Result.CompletionTokens,
                                completed.Result.CachedTokens,
                                completed.Result.CostUsd)));
                        _emittedMessages.Add(MessageKey(
                            MessageRole.Assistant,
                            exit.Iteration,
                            completed.Result.Content));
                        break;
                    case InvokeExit exit:
                        _outcome = Serialize(exit.Outcome);
                        break;
                }
            }
        }

        public void AddChild(InvocationState child)
        {
            lock (_sync)
            {
                _children.Add(child);
            }
        }

        public AtifTrajectory ToTrajectory()
        {
            lock (_sync)
            {
                AtifFinalMetrics metrics = new(
                    _promptTokens,
                    _completionTokens,
                    _cachedTokens,
                    _costUsd,
                    _iterationCount);
                AtifExtra extra = new(
                    WriterRecords,
                    depth,
                    _parentIteration,
                    _inputs,
                    _scope,
                    _recursionDisabled,
                    _historyWithheld,
                    _outcome);
                return new AtifTrajectory(
                    "ATIF-v1.7",
                    invokeId,
                    new AtifAgent("jaz", "0.0.0", modelName),
                    _steps.ToArray(),
                    metrics,
                    Notes,
                    _children.Select(static child => child.ToTrajectory()).ToArray(),
                    extra);
            }
        }

        private void AddMessage(JazMessage message, DateTimeOffset timestamp)
        {
            string key = MessageKey(
                message.Role,
                message.Sidecar?.Iteration,
                message.Content);
            if (!_emittedMessages.Add(key))
            {
                return;
            }

            string source = message.Role switch
            {
                MessageRole.System => "system",
                MessageRole.Assistant => "agent",
                _ => "user"
            };
            _steps.Add(new AtifStep(
                _stepId++,
                timestamp,
                source,
                message.Content,
                0,
                null));
        }

        private static string MessageKey(
            MessageRole role,
            int? iteration,
            string? content) =>
            string.Join('\u001f', role, iteration, content);

        private static Dictionary<string, string> Render(IReadOnlyDictionary<string, object?> values) =>
            values.ToDictionary(
                static pair => pair.Key,
                static pair => ValueRenderer.RenderText(pair.Value),
                StringComparer.Ordinal);

        private static AtifOutcome Serialize(SpanOutcome outcome) =>
            outcome switch
            {
                Completed<TerminalExecResult> completed => completed.Result is Return returned
                    ? new AtifOutcome("completed", ValueRenderer.RenderText(returned.Value), null)
                    : new AtifOutcome(
                        "completed",
                        null,
                        (completed.Result as Raise)?.Exception.Message),
                Aborted aborted => new AtifOutcome("aborted", null, aborted.Exception.Message),
                Failed failed => new AtifOutcome("failed", null, failed.Exception.Message),
                _ => new AtifOutcome("completed", null, null)
            };
    }
}
