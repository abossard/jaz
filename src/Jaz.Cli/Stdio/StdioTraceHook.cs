using System.Collections.Concurrent;
using System.Diagnostics;

namespace Jaz;

internal sealed class StdioTraceHook : Hook
{
    private const int MaxMessageLength = 12_000;
    private const int MaxFieldLength = 16_000;
    private const int MaxMessagesPerEvent = 64;

    private readonly string _requestId;
    private readonly Func<long> _nextSeq;
    private readonly Action<JazTraceEvent> _emit;
    private readonly Func<IReadOnlyCollection<string>> _getSecrets;
    private readonly ConcurrentDictionary<string, long> _spanStartTimestamps = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, ParentLink> _parents = new(StringComparer.Ordinal);
    private readonly Lock _statsSync = new();

    private string? _rootInvokeId;
    private int _steps;
    private long _promptTokens;
    private long _completionTokens;
    private long _cachedTokens;
    private decimal _costUsd;

    public StdioTraceHook(
        string requestId,
        Func<long> nextSeq,
        Action<JazTraceEvent> emit,
        Func<IReadOnlyCollection<string>> getSecrets)
    {
        _requestId = requestId;
        _nextSeq = nextSeq;
        _emit = emit;
        _getSecrets = getSecrets;
    }

    public override bool CanActivateLocally => false;

    public string? RootInvokeId
    {
        get
        {
            lock (_statsSync)
            {
                return _rootInvokeId;
            }
        }
    }

    public (int Steps, long PromptTokens, long CompletionTokens, long CachedTokens, decimal CostUsd) GetSummary()
    {
        lock (_statsSync)
        {
            return (_steps, _promptTokens, _completionTokens, _cachedTokens, _costUsd);
        }
    }

    public override IEnumerable<HookEffect> OnInvokeEnter(InvokeEnter @event)
    {
        string key = InvokeKey(@event.InvokeId);
        _spanStartTimestamps[key] = Stopwatch.GetTimestamp();
        _parents[@event.InvokeId] = new ParentLink(@event.ParentInvokeId, @event.ParentReplIteration);

        lock (_statsSync)
        {
            if (_rootInvokeId is null && @event.ParentInvokeId is null)
            {
                _rootInvokeId = @event.InvokeId;
            }
        }

        IReadOnlyCollection<string> secrets = _getSecrets();
        string? prompt = ExtractPrompt(@event.Inputs, secrets);
        string? target = ReadString(@event.Blackboard, "cli_target");
        string? returnType = ReadString(@event.Blackboard, "cli_return_type");

        Emit(new JazTraceEvent
        {
            Seq = _nextSeq(),
            RequestId = _requestId,
            InvokeId = @event.InvokeId,
            ParentInvokeId = @event.ParentInvokeId,
            ParentReplIteration = @event.ParentReplIteration,
            Depth = @event.Depth,
            Span = "invoke",
            Stage = "enter",
            TimestampUtc = @event.Timestamp,
            ElapsedMs = 0,
            Model = @event.Config.Llm.ModelInfo.Name,
            Prompt = prompt,
            Target = target,
            ReturnType = returnType
        });
        return Array.Empty<HookEffect>();
    }

    public override IEnumerable<HookEffect> OnInvokeSend(InvokeSend @event)
    {
        ParentLink parent = GetParent(@event.InvokeId);
        IReadOnlyCollection<string> secrets = _getSecrets();
        Emit(new JazTraceEvent
        {
            Seq = _nextSeq(),
            RequestId = _requestId,
            InvokeId = @event.InvokeId,
            ParentInvokeId = parent.ParentInvokeId,
            ParentReplIteration = parent.ParentReplIteration,
            Depth = @event.Depth,
            Span = "invoke",
            Stage = "send",
            TimestampUtc = @event.Timestamp,
            ElapsedMs = ElapsedSince(InvokeKey(@event.InvokeId)),
            Model = @event.Config.Llm.ModelInfo.Name,
            Prompt = ExtractPrompt(@event.Inputs, secrets)
        });
        return Array.Empty<HookEffect>();
    }

    public override IEnumerable<HookEffect> OnInvokeComplete(InvokeComplete @event)
    {
        ParentLink parent = GetParent(@event.InvokeId);
        IReadOnlyCollection<string> secrets = _getSecrets();
        (string outcome, string? returnValue, string? exception) = DescribeTerminal(@event.Result, secrets);
        Emit(new JazTraceEvent
        {
            Seq = _nextSeq(),
            RequestId = _requestId,
            InvokeId = @event.InvokeId,
            ParentInvokeId = parent.ParentInvokeId,
            ParentReplIteration = parent.ParentReplIteration,
            Depth = @event.Depth,
            Span = "invoke",
            Stage = "complete",
            TimestampUtc = @event.Timestamp,
            ElapsedMs = ElapsedSince(InvokeKey(@event.InvokeId)),
            Model = @event.Config.Llm.ModelInfo.Name,
            Outcome = outcome,
            ReturnValue = returnValue,
            Exception = exception
        });
        return Array.Empty<HookEffect>();
    }

    public override IEnumerable<HookEffect> OnInvokeExit(InvokeExit @event)
    {
        ParentLink parent = GetParent(@event.InvokeId);
        IReadOnlyCollection<string> secrets = _getSecrets();
        double elapsed = ElapsedAndRemove(InvokeKey(@event.InvokeId));
        (string outcome, string? returnValue, string? exception) = DescribeInvokeOutcome(@event.Outcome, secrets);
        Emit(new JazTraceEvent
        {
            Seq = _nextSeq(),
            RequestId = _requestId,
            InvokeId = @event.InvokeId,
            ParentInvokeId = parent.ParentInvokeId,
            ParentReplIteration = parent.ParentReplIteration,
            Depth = @event.Depth,
            Span = "invoke",
            Stage = "exit",
            TimestampUtc = @event.Timestamp,
            ElapsedMs = elapsed,
            Model = @event.Config.Llm.ModelInfo.Name,
            Outcome = outcome,
            ReturnValue = returnValue,
            Exception = exception
        });
        return Array.Empty<HookEffect>();
    }

    public override IEnumerable<HookEffect> OnLlmQueryEnter(LlmQueryEnter @event)
    {
        _spanStartTimestamps[LlmKey(@event.InvokeId, @event.Iteration)] = Stopwatch.GetTimestamp();
        ParentLink parent = GetParent(@event.InvokeId);
        IReadOnlyCollection<string> secrets = _getSecrets();
        Emit(new JazTraceEvent
        {
            Seq = _nextSeq(),
            RequestId = _requestId,
            InvokeId = @event.InvokeId,
            ParentInvokeId = parent.ParentInvokeId,
            ParentReplIteration = parent.ParentReplIteration,
            Depth = @event.Depth,
            Iteration = @event.Iteration,
            Span = "llm_query",
            Stage = "enter",
            TimestampUtc = @event.Timestamp,
            ElapsedMs = 0,
            Model = @event.Config.Llm.ModelInfo.Name,
            Messages = MapMessages(@event.Messages, secrets)
        });
        return Array.Empty<HookEffect>();
    }

    public override IEnumerable<HookEffect> OnLlmQuerySend(LlmQuerySend @event)
    {
        ParentLink parent = GetParent(@event.InvokeId);
        IReadOnlyCollection<string> secrets = _getSecrets();
        Emit(new JazTraceEvent
        {
            Seq = _nextSeq(),
            RequestId = _requestId,
            InvokeId = @event.InvokeId,
            ParentInvokeId = parent.ParentInvokeId,
            ParentReplIteration = parent.ParentReplIteration,
            Depth = @event.Depth,
            Iteration = @event.Iteration,
            Span = "llm_query",
            Stage = "send",
            TimestampUtc = @event.Timestamp,
            ElapsedMs = ElapsedSince(LlmKey(@event.InvokeId, @event.Iteration)),
            Model = @event.Config.Llm.ModelInfo.Name,
            Messages = MapMessages(@event.Messages, secrets)
        });
        return Array.Empty<HookEffect>();
    }

    public override IEnumerable<HookEffect> OnLlmQueryRetry(LlmQueryRetry @event)
    {
        ParentLink parent = GetParent(@event.InvokeId);
        IReadOnlyCollection<string> secrets = _getSecrets();
        Emit(new JazTraceEvent
        {
            Seq = _nextSeq(),
            RequestId = _requestId,
            InvokeId = @event.InvokeId,
            ParentInvokeId = parent.ParentInvokeId,
            ParentReplIteration = parent.ParentReplIteration,
            Depth = @event.Depth,
            Iteration = @event.Iteration,
            Span = "llm_query",
            Stage = "retry",
            TimestampUtc = @event.Timestamp,
            ElapsedMs = ElapsedSince(LlmKey(@event.InvokeId, @event.Iteration)),
            Model = @event.Config.Llm.ModelInfo.Name,
            Exception = FormatException(@event.Exception, secrets),
            Outcome = "retry",
            RetryAttempt = @event.Attempt,
            RetryDelayMs = Math.Round(@event.Delay.TotalMilliseconds, 2),
            FailureKind = @event.FailureKind.ToString()
        });
        return Array.Empty<HookEffect>();
    }

    public override IEnumerable<HookEffect> OnLlmQueryComplete(LlmQueryComplete @event)
    {
        ParentLink parent = GetParent(@event.InvokeId);
        IReadOnlyCollection<string> secrets = _getSecrets();
        Emit(new JazTraceEvent
        {
            Seq = _nextSeq(),
            RequestId = _requestId,
            InvokeId = @event.InvokeId,
            ParentInvokeId = parent.ParentInvokeId,
            ParentReplIteration = parent.ParentReplIteration,
            Depth = @event.Depth,
            Iteration = @event.Iteration,
            Span = "llm_query",
            Stage = "complete",
            TimestampUtc = @event.Timestamp,
            ElapsedMs = ElapsedSince(LlmKey(@event.InvokeId, @event.Iteration)),
            Model = @event.Config.Llm.ModelInfo.Name,
            PromptTokens = @event.Response.PromptTokens,
            CompletionTokens = @event.Response.CompletionTokens,
            CachedTokens = @event.Response.CachedTokens,
            CostUsd = @event.Response.CostUsd,
            ResponseText = SecretRedactor.BoundAndRedact(@event.Response.Content, MaxFieldLength, secrets),
            Outcome = "completed"
        });
        return Array.Empty<HookEffect>();
    }

    public override IEnumerable<HookEffect> OnLlmQueryExit(LlmQueryExit @event)
    {
        ParentLink parent = GetParent(@event.InvokeId);
        IReadOnlyCollection<string> secrets = _getSecrets();
        double elapsed = ElapsedAndRemove(LlmKey(@event.InvokeId, @event.Iteration));

        LlmResponse? response = (@event.Outcome as Completed<LlmResponse>)?.Result;
        if (response is not null)
        {
            lock (_statsSync)
            {
                _promptTokens += response.PromptTokens ?? 0;
                _completionTokens += response.CompletionTokens ?? 0;
                _cachedTokens += response.CachedTokens ?? 0;
                _costUsd += response.CostUsd ?? 0m;
            }
        }

        (string outcome, string? exception) = DescribeGenericOutcome(@event.Outcome, secrets);
        Emit(new JazTraceEvent
        {
            Seq = _nextSeq(),
            RequestId = _requestId,
            InvokeId = @event.InvokeId,
            ParentInvokeId = parent.ParentInvokeId,
            ParentReplIteration = parent.ParentReplIteration,
            Depth = @event.Depth,
            Iteration = @event.Iteration,
            Span = "llm_query",
            Stage = "exit",
            TimestampUtc = @event.Timestamp,
            ElapsedMs = elapsed,
            Model = @event.Config.Llm.ModelInfo.Name,
            PromptTokens = response?.PromptTokens,
            CompletionTokens = response?.CompletionTokens,
            CachedTokens = response?.CachedTokens,
            CostUsd = response?.CostUsd,
            ResponseText = SecretRedactor.BoundAndRedact(response?.Content, MaxFieldLength, secrets),
            Exception = exception,
            Outcome = outcome
        });
        return Array.Empty<HookEffect>();
    }

    public override IEnumerable<HookEffect> OnReplExecEnter(ReplExecEnter @event)
    {
        _spanStartTimestamps[ReplKey(@event.InvokeId, @event.Iteration)] = Stopwatch.GetTimestamp();
        ParentLink parent = GetParent(@event.InvokeId);
        IReadOnlyCollection<string> secrets = _getSecrets();
        Emit(new JazTraceEvent
        {
            Seq = _nextSeq(),
            RequestId = _requestId,
            InvokeId = @event.InvokeId,
            ParentInvokeId = parent.ParentInvokeId,
            ParentReplIteration = parent.ParentReplIteration,
            Depth = @event.Depth,
            Iteration = @event.Iteration,
            Span = "repl_exec",
            Stage = "enter",
            TimestampUtc = @event.Timestamp,
            ElapsedMs = 0,
            Model = @event.Config.Llm.ModelInfo.Name,
            Code = SecretRedactor.BoundAndRedact(@event.Code, MaxFieldLength, secrets)
        });
        return Array.Empty<HookEffect>();
    }

    public override IEnumerable<HookEffect> OnReplExecSend(ReplExecSend @event)
    {
        ParentLink parent = GetParent(@event.InvokeId);
        IReadOnlyCollection<string> secrets = _getSecrets();
        Emit(new JazTraceEvent
        {
            Seq = _nextSeq(),
            RequestId = _requestId,
            InvokeId = @event.InvokeId,
            ParentInvokeId = parent.ParentInvokeId,
            ParentReplIteration = parent.ParentReplIteration,
            Depth = @event.Depth,
            Iteration = @event.Iteration,
            Span = "repl_exec",
            Stage = "send",
            TimestampUtc = @event.Timestamp,
            ElapsedMs = ElapsedSince(ReplKey(@event.InvokeId, @event.Iteration)),
            Model = @event.Config.Llm.ModelInfo.Name,
            Code = SecretRedactor.BoundAndRedact(@event.Code, MaxFieldLength, secrets)
        });
        return Array.Empty<HookEffect>();
    }

    public override IEnumerable<HookEffect> OnReplExecComplete(ReplExecComplete @event)
    {
        ParentLink parent = GetParent(@event.InvokeId);
        IReadOnlyCollection<string> secrets = _getSecrets();
        (string outcome, string? stdout, string? returnValue, string? exception) =
            DescribeExecResult(@event.ExecResult, secrets);
        Emit(new JazTraceEvent
        {
            Seq = _nextSeq(),
            RequestId = _requestId,
            InvokeId = @event.InvokeId,
            ParentInvokeId = parent.ParentInvokeId,
            ParentReplIteration = parent.ParentReplIteration,
            Depth = @event.Depth,
            Iteration = @event.Iteration,
            Span = "repl_exec",
            Stage = "complete",
            TimestampUtc = @event.Timestamp,
            ElapsedMs = ElapsedSince(ReplKey(@event.InvokeId, @event.Iteration)),
            Model = @event.Config.Llm.ModelInfo.Name,
            Stdout = stdout,
            ReturnValue = returnValue,
            Exception = exception,
            Outcome = outcome
        });
        return Array.Empty<HookEffect>();
    }

    public override IEnumerable<HookEffect> OnReplExecExit(ReplExecExit @event)
    {
        ParentLink parent = GetParent(@event.InvokeId);
        IReadOnlyCollection<string> secrets = _getSecrets();
        double elapsed = ElapsedAndRemove(ReplKey(@event.InvokeId, @event.Iteration));

        lock (_statsSync)
        {
            _steps++;
        }

        string outcome;
        string? stdout = null;
        string? returnValue = null;
        string? exception = null;

        if (@event.Outcome is Completed<ExecResult> completed)
        {
            (outcome, stdout, returnValue, exception) = DescribeExecResult(completed.Result, secrets);
        }
        else
        {
            (outcome, exception) = DescribeGenericOutcome(@event.Outcome, secrets);
        }

        Emit(new JazTraceEvent
        {
            Seq = _nextSeq(),
            RequestId = _requestId,
            InvokeId = @event.InvokeId,
            ParentInvokeId = parent.ParentInvokeId,
            ParentReplIteration = parent.ParentReplIteration,
            Depth = @event.Depth,
            Iteration = @event.Iteration,
            Span = "repl_exec",
            Stage = "exit",
            TimestampUtc = @event.Timestamp,
            ElapsedMs = elapsed,
            Model = @event.Config.Llm.ModelInfo.Name,
            Stdout = stdout,
            ReturnValue = returnValue,
            Exception = exception,
            Outcome = outcome
        });
        return Array.Empty<HookEffect>();
    }

    private void Emit(JazTraceEvent traceEvent) => _emit(traceEvent);

    private ParentLink GetParent(string invokeId) =>
        _parents.TryGetValue(invokeId, out ParentLink link) ? link : default;

    private double ElapsedSince(string key) =>
        _spanStartTimestamps.TryGetValue(key, out long started)
            ? Math.Round(Stopwatch.GetElapsedTime(started).TotalMilliseconds, 2)
            : 0;

    private double ElapsedAndRemove(string key) =>
        _spanStartTimestamps.TryRemove(key, out long started)
            ? Math.Round(Stopwatch.GetElapsedTime(started).TotalMilliseconds, 2)
            : 0;

    private static string InvokeKey(string invokeId) => "invoke:" + invokeId;

    private static string LlmKey(string invokeId, int iteration) => $"llm:{invokeId}:{iteration}";

    private static string ReplKey(string invokeId, int iteration) => $"repl:{invokeId}:{iteration}";

    private static IReadOnlyList<TraceMessage> MapMessages(
        IReadOnlyList<JazMessage> messages,
        IReadOnlyCollection<string> secrets)
    {
        int start = Math.Max(0, messages.Count - MaxMessagesPerEvent);
        List<TraceMessage> mapped = new(messages.Count - start);
        for (int index = start; index < messages.Count; index++)
        {
            JazMessage message = messages[index];
            string role = message.Role switch
            {
                MessageRole.System => "system",
                MessageRole.Assistant => "assistant",
                _ => "user"
            };
            string content = SecretRedactor.BoundAndRedact(
                message.Content ?? string.Empty,
                MaxMessageLength,
                secrets) ?? string.Empty;
            mapped.Add(new TraceMessage(role, content, message.Provenance.ToString().ToLowerInvariant()));
        }

        return mapped;
    }

    private static string? ExtractPrompt(
        IReadOnlyDictionary<string, object?> inputs,
        IReadOnlyCollection<string> secrets)
    {
        if (inputs.Count == 0)
        {
            return null;
        }

        if (inputs.TryGetValue("prompt", out object? promptValue))
        {
            return SecretRedactor.BoundAndRedact(ValueRenderer.RenderText(promptValue), MaxFieldLength, secrets);
        }

        string rendered = string.Join(
            ", ",
            inputs.Select(static pair => $"{pair.Key}={ValueRenderer.RenderText(pair.Value)}"));
        return SecretRedactor.BoundAndRedact(rendered, MaxFieldLength, secrets);
    }

    private static (string Outcome, string? ReturnValue, string? Exception) DescribeTerminal(
        TerminalExecResult result,
        IReadOnlyCollection<string> secrets) =>
        result switch
        {
            Return returned => (
                "completed",
                SecretRedactor.BoundAndRedact(ValueRenderer.RenderText(returned.Value), MaxFieldLength, secrets),
                null),
            Raise raised => (
                "raised",
                null,
                FormatException(raised.Exception, secrets)),
            _ => ("completed", null, null)
        };

    private static (string Outcome, string? ReturnValue, string? Exception) DescribeInvokeOutcome(
        SpanOutcome outcome,
        IReadOnlyCollection<string> secrets) =>
        outcome switch
        {
            Completed<TerminalExecResult> completed => DescribeTerminal(completed.Result, secrets),
            Aborted aborted => (
                aborted.Exception is OperationCanceledException or RequestAbortedException ? "cancelled" : "aborted",
                null,
                FormatException(aborted.Exception, secrets)),
            Failed failed => (
                failed.Exception is OperationCanceledException or RequestAbortedException ? "cancelled" : "failed",
                null,
                FormatException(failed.Exception, secrets)),
            _ => ("completed", null, null)
        };

    private static (string Outcome, string? Stdout, string? ReturnValue, string? Exception) DescribeExecResult(
        ExecResult result,
        IReadOnlyCollection<string> secrets) =>
        result switch
        {
            Continue continuation => (
                continuation.Exception is null ? "completed" : "failed",
                SecretRedactor.BoundAndRedact(continuation.Output, MaxFieldLength, secrets),
                null,
                continuation.Exception is null ? null : FormatException(continuation.Exception, secrets)),
            Return returned => (
                "completed",
                null,
                SecretRedactor.BoundAndRedact(ValueRenderer.RenderText(returned.Value), MaxFieldLength, secrets),
                null),
            Raise raised => (
                "raised",
                null,
                null,
                FormatException(raised.Exception, secrets)),
            _ => ("completed", null, null, null)
        };

    private static (string Outcome, string? Exception) DescribeGenericOutcome(
        SpanOutcome outcome,
        IReadOnlyCollection<string> secrets) =>
        outcome switch
        {
            Aborted aborted => (
                aborted.Exception is OperationCanceledException or RequestAbortedException ? "cancelled" : "aborted",
                FormatException(aborted.Exception, secrets)),
            Failed failed => (
                failed.Exception is OperationCanceledException or RequestAbortedException ? "cancelled" : "failed",
                FormatException(failed.Exception, secrets)),
            _ => ("completed", null)
        };

    private static string FormatException(Exception exception, IReadOnlyCollection<string> secrets) =>
        SecretRedactor.BoundAndRedact(
            $"{exception.GetType().Name}: {exception.Message}",
            MaxFieldLength,
            secrets) ?? exception.GetType().Name;

    private static string? ReadString(IReadOnlyDictionary<string, object?> values, string key) =>
        values.TryGetValue(key, out object? value) ? value as string : null;

    private readonly record struct ParentLink(string? ParentInvokeId, int? ParentReplIteration);
}
