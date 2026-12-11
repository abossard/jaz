using System.Globalization;
using System.Text;

namespace Jaz;

internal sealed class CliStepTrace
{
    public int Iteration { get; init; }

    public string Code { get; init; } = string.Empty;

    public string? ModelResponse { get; init; }

    public string Output { get; init; } = string.Empty;

    public string? Exception { get; init; }

    public string? Model { get; init; }

    public long? PromptTokens { get; init; }

    public long? CompletionTokens { get; init; }

    public long? CachedTokens { get; init; }

    public decimal? CostUsd { get; init; }
}

internal sealed class CliInvocationTrace
{
    private readonly List<CliStepTrace> _steps = [];

    public CliInvocationTrace(
        string invokeId,
        string? parentInvokeId,
        int depth,
        string? prompt,
        string? target,
        string? returnType,
        DateTimeOffset started)
    {
        InvokeId = invokeId;
        ParentInvokeId = parentInvokeId;
        Depth = depth;
        Prompt = prompt;
        Target = target;
        ReturnType = returnType;
        Started = started;
    }

    public string InvokeId { get; }

    public string? ParentInvokeId { get; }

    public int Depth { get; }

    public string? Prompt { get; }

    public string? Target { get; }

    public string? ReturnType { get; }

    public DateTimeOffset Started { get; }

    public DateTimeOffset? Ended { get; set; }

    public string? Outcome { get; set; }

    public string? Value { get; set; }

    public string? Exception { get; set; }

    public IReadOnlyList<CliStepTrace> Steps
    {
        get
        {
            lock (_steps)
            {
                return _steps.ToArray();
            }
        }
    }

    internal void AddStep(CliStepTrace step)
    {
        lock (_steps)
        {
            _steps.Add(step);
        }
    }
}

internal sealed class CliTraceHook(SessionLog log) : Hook
{
    private readonly Lock _sync = new();
    private readonly List<CliInvocationTrace> _invocations = [];
    private readonly Dictionary<string, Dictionary<int, string>> _code =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<int, LlmResponse>> _responses =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, ModelInfo> _models =
        new(StringComparer.Ordinal);

    public IReadOnlyList<CliInvocationTrace> Invocations
    {
        get
        {
            lock (_sync)
            {
                return _invocations.ToArray();
            }
        }
    }

    public CliInvocationTrace? LastRoot
    {
        get
        {
            lock (_sync)
            {
                return _invocations.LastOrDefault(
                    static invocation => invocation.ParentInvokeId is null);
            }
        }
    }

    public override IEnumerable<HookEffect> OnInvokeEnter(InvokeEnter @event)
    {
        string? prompt = @event.Inputs.TryGetValue("prompt", out object? value)
            ? ValueRenderer.RenderText(value)
            : null;
        string? target = ReadString(@event.Blackboard, "cli_target");
        string? returnType = ReadString(@event.Blackboard, "cli_return_type");
        CliInvocationTrace trace = new(
            @event.InvokeId,
            @event.ParentInvokeId,
            @event.Depth,
            prompt,
            target,
            returnType,
            @event.Timestamp);
        lock (_sync)
        {
            _invocations.Add(trace);
            _code[@event.InvokeId] = [];
            _responses[@event.InvokeId] = [];
            _models[@event.InvokeId] = @event.Config.Llm.ModelInfo;
        }

        log.Write(new CliSessionRecord
        {
            Type = "invoke",
            InvokeId = @event.InvokeId,
            ParentInvokeId = @event.ParentInvokeId,
            Depth = @event.Depth,
            Prompt = prompt,
            Target = target,
            ReturnType = returnType,
            Model = @event.Config.Llm.ModelInfo.Name
        });
        return Array.Empty<HookEffect>();
    }

    public override IEnumerable<HookEffect> OnLlmQueryComplete(LlmQueryComplete @event)
    {
        lock (_sync)
        {
            if (_responses.TryGetValue(@event.InvokeId, out Dictionary<int, LlmResponse>? values))
            {
                values[@event.Iteration] = @event.Response;
            }
        }

        return Array.Empty<HookEffect>();
    }

    public override IEnumerable<HookEffect> OnReplExecSend(ReplExecSend @event)
    {
        lock (_sync)
        {
            if (_code.TryGetValue(@event.InvokeId, out Dictionary<int, string>? values))
            {
                values[@event.Iteration] = @event.Code;
            }
        }

        return Array.Empty<HookEffect>();
    }

    public override IEnumerable<HookEffect> OnReplExecExit(ReplExecExit @event)
    {
        string code = string.Empty;
        LlmResponse? response = null;
        ModelInfo model = default!;
        lock (_sync)
        {
            if (_code.TryGetValue(@event.InvokeId, out Dictionary<int, string>? codes) &&
                codes.TryGetValue(@event.Iteration, out string? foundCode))
            {
                code = foundCode;
            }

            if (_responses.TryGetValue(@event.InvokeId, out Dictionary<int, LlmResponse>? responses))
            {
                responses.TryGetValue(@event.Iteration, out response);
            }

            _models.TryGetValue(@event.InvokeId, out model!);
        }

        (string output, string? exception) = DescribeStep(@event.Outcome);
        CliStepTrace step = new()
        {
            Iteration = @event.Iteration,
            Code = code,
            ModelResponse = response?.Content,
            Output = output,
            Exception = exception,
            Model = model.Name ?? @event.Config.Llm.ModelInfo.Name,
            PromptTokens = response?.PromptTokens,
            CompletionTokens = response?.CompletionTokens,
            CachedTokens = response?.CachedTokens,
            CostUsd = response?.CostUsd
        };
        CliInvocationTrace? trace = Find(@event.InvokeId);
        trace?.AddStep(step);
        log.Write(new CliSessionRecord
        {
            Type = "step",
            InvokeId = @event.InvokeId,
            Iteration = @event.Iteration,
            Code = step.Code,
            ModelResponse = step.ModelResponse,
            Output = step.Output,
            Exception = step.Exception,
            Model = step.Model,
            PromptTokens = step.PromptTokens,
            CompletionTokens = step.CompletionTokens,
            CachedTokens = step.CachedTokens,
            CostUsd = step.CostUsd
        });
        return Array.Empty<HookEffect>();
    }

    public override IEnumerable<HookEffect> OnInvokeExit(InvokeExit @event)
    {
        CliInvocationTrace? trace = Find(@event.InvokeId);
        if (trace is not null)
        {
            trace.Ended = @event.Timestamp;
            (trace.Outcome, trace.Value, trace.Exception) = Describe(@event.Outcome);
        }

        log.Write(new CliSessionRecord
        {
            Type = "invoke_end",
            InvokeId = @event.InvokeId,
            Outcome = trace?.Outcome ?? "unknown",
            Value = trace?.Value,
            Exception = trace?.Exception,
            DurationSeconds = trace is null
                ? null
                : (@event.Timestamp - trace.Started).TotalSeconds,
            StepCount = trace?.Steps.Count
        });
        return Array.Empty<HookEffect>();
    }

    public string RenderLastSteps()
    {
        CliInvocationTrace? root = LastRoot;
        if (root is null)
        {
            return "No agent steps have run.";
        }

        IReadOnlyList<CliInvocationTrace> tree;
        lock (_sync)
        {
            tree = _invocations
                .Where(invocation =>
                    invocation.InvokeId == root.InvokeId ||
                    HasAncestor(invocation, root.InvokeId, _invocations))
                .ToArray();
        }

        StringBuilder text = new();
        foreach (CliInvocationTrace invocation in tree)
        {
            if (text.Length > 0)
            {
                text.AppendLine();
            }

            text.Append(invocation.Depth == root.Depth ? "invoke" : "  child");
            text.Append(' ');
            text.Append(invocation.InvokeId);
            if (!string.IsNullOrWhiteSpace(invocation.Prompt))
            {
                text.Append(" · ").Append(invocation.Prompt);
            }

            foreach (CliStepTrace step in invocation.Steps)
            {
                text.AppendLine();
                text.Append("  step ")
                    .Append(step.Iteration + 1)
                    .Append(" · ");
                text.AppendLine(step.Code);
                if (step.Output.Length > 0)
                {
                    text.Append("  output: ").Append(step.Output.TrimEnd());
                }
            }

            if (invocation.Value is not null || invocation.Exception is not null)
            {
                text.AppendLine();
                text.Append("  ").Append(invocation.Exception ?? invocation.Value);
            }
        }

        return text.ToString().TrimEnd();
    }

    public string LastCode()
    {
        CliInvocationTrace? root = LastRoot;
        return root is null
            ? string.Empty
            : string.Join(
                Environment.NewLine,
                root.Steps
                    .Select(static step => step.Code)
                    .Where(static code => code.Length > 0));
    }

    public string? AnswerAt(int index)
    {
        IReadOnlyList<CliInvocationTrace> roots;
        lock (_sync)
        {
            roots = _invocations
                .Where(static invocation => invocation.ParentInvokeId is null)
                .Reverse()
                .ToArray();
        }

        return index >= 1 && index <= roots.Count
            ? roots[index - 1].Value
            : null;
    }

    private CliInvocationTrace? Find(string invokeId)
    {
        lock (_sync)
        {
            return _invocations.LastOrDefault(
                invocation => invocation.InvokeId == invokeId);
        }
    }

    private static (string Output, string? Exception) Describe(ExecResult result) =>
        result switch
        {
            Continue continuation => (
                continuation.Output,
                continuation.Exception is null ? null : SafeException(continuation.Exception)),
            Raise raised => (string.Empty, SafeException(raised.Exception)),
            Return => (string.Empty, null),
            _ => (string.Empty, null)
        };

    private static (string Output, string? Exception) DescribeStep(
        SpanOutcome outcome) =>
        outcome switch
        {
            Completed<ExecResult> completed => Describe(completed.Result),
            Aborted aborted => (string.Empty, SafeException(aborted.Exception)),
            Failed failed => (string.Empty, SafeException(failed.Exception)),
            _ => (string.Empty, null)
        };

    private static (string Outcome, string? Value, string? Exception) Describe(SpanOutcome outcome) =>
        outcome switch
        {
            Completed<TerminalExecResult> completed when completed.Result is Return returned =>
                ("completed", ValueRenderer.RenderText(returned.Value), null),
            Completed<TerminalExecResult> completed when completed.Result is Raise raised =>
                ("raised", null, SafeException(raised.Exception)),
            Completed<TerminalExecResult> => ("completed", null, null),
            Aborted aborted => ("aborted", null, SafeException(aborted.Exception)),
            Failed failed => ("failed", null, SafeException(failed.Exception)),
            _ => ("unknown", null, null)
        };

    private static string SafeException(Exception exception) =>
        $"{exception.GetType().Name}: {exception.Message}";

    private static string? ReadString(
        IReadOnlyDictionary<string, object?> values,
        string key) =>
        values.TryGetValue(key, out object? value) ? value as string : null;

    private static bool HasAncestor(
        CliInvocationTrace invocation,
        string rootId,
        IReadOnlyList<CliInvocationTrace> invocations)
    {
        string? parent = invocation.ParentInvokeId;
        HashSet<string> seen = new(StringComparer.Ordinal);
        while (parent is not null && seen.Add(parent))
        {
            if (parent == rootId)
            {
                return true;
            }

            parent = invocations.LastOrDefault(item => item.InvokeId == parent)?.ParentInvokeId;
        }

        return false;
    }
}
