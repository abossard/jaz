using System.Globalization;
using System.Text.Json;

namespace Jaz;

internal static class TraceFileLoader
{
    private const int MaxFieldLength = 16_000;

    public static (string Format, IReadOnlyList<JazTraceEvent> Events) Load(
        string path,
        IReadOnlyCollection<string>? secrets = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException($"Trace file '{path}' was not found.", fullPath);
        }

        string content = File.ReadAllText(fullPath);
        return LoadFromContent(content, fullPath, secrets);
    }

    public static (string Format, IReadOnlyList<JazTraceEvent> Events) LoadFromContent(
        string content,
        string? fileName = null,
        IReadOnlyCollection<string>? secrets = null)
    {
        ArgumentNullException.ThrowIfNull(content);
        string trimmed = content.TrimStart();
        if (trimmed.Length == 0)
        {
            return ("jsonl", Array.Empty<JazTraceEvent>());
        }

        if ((!string.IsNullOrWhiteSpace(fileName) &&
             fileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) ||
            trimmed.StartsWith('[') ||
            LooksLikeAtifJson(trimmed))
        {
            return ("atif-v1.7", ParseAtifJson(trimmed, secrets));
        }

        return ("jsonl", ParseJsonl(content, secrets));
    }

    internal static IReadOnlyList<JazTraceEvent> ParseJsonl(
        string content,
        IReadOnlyCollection<string>? secrets = null)
    {
        List<CliSessionRecord> records = [];
        List<JazTraceEvent> directEvents = [];
        using StringReader reader = new(content);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            try
            {
                JazTraceEvent? direct = TryParseDirectEvent(line, secrets);
                if (direct is not null)
                {
                    directEvents.Add(direct);
                    continue;
                }

                CliSessionRecord? record = JsonSerializer.Deserialize(
                    line,
                    CliJsonContext.Default.CliSessionRecord);
                if (record is not null)
                {
                    records.Add(record);
                }
            }
            catch (JsonException) when (reader.Peek() == -1)
            {
                break;
            }
        }

        if (directEvents.Count > 0 && records.Count == 0)
        {
            return directEvents;
        }

        long seq = 0;
        string requestId = records
            .FirstOrDefault(static record => !string.IsNullOrWhiteSpace(record.SessionId))
            ?.SessionId ?? "loaded-jsonl";

        Dictionary<string, (string? ParentId, int Depth, string? Model)> invokeInfo =
            new(StringComparer.Ordinal);
        List<JazTraceEvent> events = [];

        foreach (CliSessionRecord record in records)
        {
            switch (record.Type)
            {
                case "invoke":
                {
                    string invokeId = record.InvokeId ?? ("invoke-" + (++seq).ToString(CultureInfo.InvariantCulture));
                    string? parentId = SanitizeParent(invokeId, record.ParentInvokeId, invokeInfo);
                    int depth = record.Depth ?? (parentId is not null && invokeInfo.TryGetValue(parentId, out var p) ? p.Depth + 1 : 1);
                    invokeInfo[invokeId] = (parentId, depth, record.Model);

                    events.Add(new JazTraceEvent
                    {
                        Seq = ++seq,
                        RequestId = requestId,
                        InvokeId = invokeId,
                        ParentInvokeId = parentId,
                        Depth = depth,
                        Span = "invoke",
                        Stage = "enter",
                        TimestampUtc = record.Time,
                        ElapsedMs = 0,
                        Model = record.Model,
                        Prompt = SecretRedactor.BoundAndRedact(record.Prompt, MaxFieldLength, secrets),
                        Target = record.Target,
                        ReturnType = record.ReturnType
                    });
                    break;
                }
                case "step":
                {
                    string invokeId = record.InvokeId ?? "unknown";
                    (string? parentId, int depth, string? invokeModel) =
                        invokeInfo.TryGetValue(invokeId, out var info)
                            ? info
                            : (null, record.Depth ?? 1, null);
                    string? model = record.Model ?? invokeModel;
                    int iteration = record.Iteration ?? 0;

                    events.Add(new JazTraceEvent
                    {
                        Seq = ++seq,
                        RequestId = requestId,
                        InvokeId = invokeId,
                        ParentInvokeId = parentId,
                        Depth = depth,
                        Iteration = iteration,
                        Span = "llm_query",
                        Stage = "exit",
                        TimestampUtc = record.Time,
                        ElapsedMs = 0,
                        Model = model,
                        PromptTokens = record.PromptTokens,
                        CompletionTokens = record.CompletionTokens,
                        CachedTokens = record.CachedTokens,
                        CostUsd = record.CostUsd,
                        ResponseText = SecretRedactor.BoundAndRedact(record.ModelResponse, MaxFieldLength, secrets),
                        Outcome = "completed"
                    });

                    events.Add(new JazTraceEvent
                    {
                        Seq = ++seq,
                        RequestId = requestId,
                        InvokeId = invokeId,
                        ParentInvokeId = parentId,
                        Depth = depth,
                        Iteration = iteration,
                        Span = "repl_exec",
                        Stage = "exit",
                        TimestampUtc = record.Time,
                        ElapsedMs = 0,
                        Model = model,
                        Code = SecretRedactor.BoundAndRedact(record.Code, MaxFieldLength, secrets),
                        Stdout = SecretRedactor.BoundAndRedact(record.Output, MaxFieldLength, secrets),
                        Exception = SecretRedactor.BoundAndRedact(record.Exception, MaxFieldLength, secrets),
                        Outcome = record.Exception is null ? "completed" : "failed"
                    });
                    break;
                }
                case "invoke_end":
                {
                    string invokeId = record.InvokeId ?? "unknown";
                    (string? parentId, int depth, string? invokeModel) =
                        invokeInfo.TryGetValue(invokeId, out var info)
                            ? info
                            : (null, record.Depth ?? 1, null);
                    events.Add(new JazTraceEvent
                    {
                        Seq = ++seq,
                        RequestId = requestId,
                        InvokeId = invokeId,
                        ParentInvokeId = parentId,
                        Depth = depth,
                        Span = "invoke",
                        Stage = "exit",
                        TimestampUtc = record.Time,
                        ElapsedMs = Math.Round((record.DurationSeconds ?? 0d) * 1000d, 2),
                        Model = invokeModel,
                        Outcome = record.Outcome ?? (record.Exception is null ? "completed" : "failed"),
                        ReturnValue = SecretRedactor.BoundAndRedact(record.Value, MaxFieldLength, secrets),
                        Exception = SecretRedactor.BoundAndRedact(record.Exception, MaxFieldLength, secrets)
                    });
                    break;
                }
                case "csharp":
                {
                    string invokeId = "repl-user-" + (++seq).ToString(CultureInfo.InvariantCulture);
                    events.Add(new JazTraceEvent
                    {
                        Seq = seq,
                        RequestId = requestId,
                        InvokeId = invokeId,
                        Depth = 1,
                        Span = "repl_user",
                        Stage = "exit",
                        TimestampUtc = record.Time,
                        ElapsedMs = Math.Round((record.DurationSeconds ?? 0d) * 1000d, 2),
                        Code = SecretRedactor.BoundAndRedact(record.Code, MaxFieldLength, secrets),
                        Stdout = SecretRedactor.BoundAndRedact(record.Output, MaxFieldLength, secrets),
                        Exception = SecretRedactor.BoundAndRedact(record.Exception, MaxFieldLength, secrets),
                        Outcome = record.Exception is null ? "completed" : "failed"
                    });
                    break;
                }
                case "turn_failed":
                {
                    string invokeId = "turn-failed-" + (++seq).ToString(CultureInfo.InvariantCulture);
                    events.Add(new JazTraceEvent
                    {
                        Seq = seq,
                        RequestId = requestId,
                        InvokeId = invokeId,
                        Depth = 1,
                        Span = "invoke",
                        Stage = "exit",
                        TimestampUtc = record.Time,
                        ElapsedMs = 0,
                        Prompt = SecretRedactor.BoundAndRedact(record.Prompt, MaxFieldLength, secrets),
                        Exception = SecretRedactor.BoundAndRedact(record.Exception, MaxFieldLength, secrets),
                        Outcome = "failed"
                    });
                    break;
                }
            }
        }

        return events;
    }

    private static JazTraceEvent? TryParseDirectEvent(
        string line,
        IReadOnlyCollection<string>? secrets)
    {
        JazTraceEvent? parsed = JsonSerializer.Deserialize(
            line,
            StdioJsonContext.Default.JazTraceEvent);
        if (parsed is null ||
            !string.Equals(parsed.Type, "event", StringComparison.Ordinal) ||
            string.IsNullOrWhiteSpace(parsed.Span) ||
            string.IsNullOrWhiteSpace(parsed.Stage))
        {
            return null;
        }

        IReadOnlyList<TraceMessage>? redactedMessages = parsed.Messages is null
            ? null
            : parsed.Messages
                .Select(message => message with
                {
                    Content = SecretRedactor.BoundAndRedact(message.Content, MaxFieldLength, secrets) ?? string.Empty
                })
                .ToArray();

        return parsed with
        {
            Messages = redactedMessages,
            ResponseText = SecretRedactor.BoundAndRedact(parsed.ResponseText, MaxFieldLength, secrets),
            Code = SecretRedactor.BoundAndRedact(parsed.Code, MaxFieldLength, secrets),
            Stdout = SecretRedactor.BoundAndRedact(parsed.Stdout, MaxFieldLength, secrets),
            Exception = SecretRedactor.BoundAndRedact(parsed.Exception, MaxFieldLength, secrets),
            ReturnValue = SecretRedactor.BoundAndRedact(parsed.ReturnValue, MaxFieldLength, secrets),
            Prompt = SecretRedactor.BoundAndRedact(parsed.Prompt, MaxFieldLength, secrets)
        };
    }

    internal static IReadOnlyList<JazTraceEvent> ParseAtifJson(
        string json,
        IReadOnlyCollection<string>? secrets = null)
    {
        AtifDocumentDto[] roots;
        if (json.StartsWith('['))
        {
            roots = JsonSerializer.Deserialize(json, StdioJsonContext.Default.AtifDocumentDtoArray) ?? [];
        }
        else
        {
            AtifDocumentDto? single = JsonSerializer.Deserialize(json, StdioJsonContext.Default.AtifDocumentDto);
            roots = single is null ? [] : [single];
        }

        long seq = 0;
        List<JazTraceEvent> events = [];
        HashSet<string> visited = new(StringComparer.Ordinal);
        string requestId = roots.FirstOrDefault()?.TrajectoryId ?? "loaded-atif";

        foreach (AtifDocumentDto root in roots)
        {
            FlattenAtif(root, parentInvokeId: null, fallbackDepth: 1, requestId, ref seq, events, visited, secrets);
        }

        return events;
    }

    private static void FlattenAtif(
        AtifDocumentDto trajectory,
        string? parentInvokeId,
        int fallbackDepth,
        string requestId,
        ref long seq,
        List<JazTraceEvent> events,
        HashSet<string> visited,
        IReadOnlyCollection<string>? secrets)
    {
        string invokeId = !string.IsNullOrWhiteSpace(trajectory.TrajectoryId)
            ? trajectory.TrajectoryId
            : "atif-" + (++seq).ToString(CultureInfo.InvariantCulture);
        if (!visited.Add(invokeId))
        {
            return;
        }

        int depth = trajectory.Extra is { Depth: > 0 } ? trajectory.Extra.Depth : fallbackDepth;
        int? parentIteration = trajectory.Extra?.ParentReplIteration;
        string? model = trajectory.Agent?.ModelName;
        IReadOnlyList<AtifStepDto> steps = trajectory.Steps ?? [];
        DateTimeOffset started = steps.Count > 0 ? steps[0].Timestamp : DateTimeOffset.UtcNow;
        DateTimeOffset ended = steps.Count > 0 ? steps[^1].Timestamp : started;

        string? prompt = null;
        if (trajectory.Extra?.Inputs is { Count: > 0 } inputs)
        {
            prompt = inputs.TryGetValue("prompt", out string? directPrompt)
                ? directPrompt
                : string.Join(", ", inputs.Select(static pair => $"{pair.Key}={pair.Value}"));
        }
        else
        {
            prompt = steps.FirstOrDefault(static step =>
                string.Equals(step.Source, "user", StringComparison.OrdinalIgnoreCase))?.Message;
        }

        events.Add(new JazTraceEvent
        {
            Seq = ++seq,
            RequestId = requestId,
            InvokeId = invokeId,
            ParentInvokeId = parentInvokeId,
            ParentReplIteration = parentIteration,
            Depth = depth,
            Span = "invoke",
            Stage = "enter",
            TimestampUtc = started,
            ElapsedMs = 0,
            Model = model,
            Prompt = SecretRedactor.BoundAndRedact(prompt, MaxFieldLength, secrets)
        });

        List<TraceMessage> conversation = [];
        int iteration = 0;
        DateTimeOffset previousTimestamp = started;

        for (int index = 0; index < steps.Count; index++)
        {
            AtifStepDto step = steps[index];
            string source = step.Source ?? "user";
            bool isAgentTurn = string.Equals(source, "agent", StringComparison.OrdinalIgnoreCase) || step.LlmCallCount > 0;

            if (!isAgentTurn)
            {
                string role = string.Equals(source, "system", StringComparison.OrdinalIgnoreCase)
                    ? "system"
                    : "user";
                conversation.Add(new TraceMessage(
                    role,
                    SecretRedactor.BoundAndRedact(step.Message ?? string.Empty, MaxFieldLength, secrets) ?? string.Empty,
                    role));
                previousTimestamp = step.Timestamp;
                continue;
            }

            double llmElapsedMs = Math.Max(0, Math.Round((step.Timestamp - previousTimestamp).TotalMilliseconds, 2));
            string? redactedResponse = SecretRedactor.BoundAndRedact(step.Message, MaxFieldLength, secrets);

            events.Add(new JazTraceEvent
            {
                Seq = ++seq,
                RequestId = requestId,
                InvokeId = invokeId,
                ParentInvokeId = parentInvokeId,
                ParentReplIteration = parentIteration,
                Depth = depth,
                Iteration = iteration,
                Span = "llm_query",
                Stage = "enter",
                TimestampUtc = previousTimestamp,
                ElapsedMs = 0,
                Model = model,
                Messages = conversation.ToArray()
            });

            events.Add(new JazTraceEvent
            {
                Seq = ++seq,
                RequestId = requestId,
                InvokeId = invokeId,
                ParentInvokeId = parentInvokeId,
                ParentReplIteration = parentIteration,
                Depth = depth,
                Iteration = iteration,
                Span = "llm_query",
                Stage = "exit",
                TimestampUtc = step.Timestamp,
                ElapsedMs = llmElapsedMs,
                Model = model,
                PromptTokens = step.Metrics?.PromptTokens,
                CompletionTokens = step.Metrics?.CompletionTokens,
                CachedTokens = step.Metrics?.CachedTokens,
                CostUsd = step.Metrics?.CostUsd,
                ResponseText = redactedResponse,
                Outcome = "completed"
            });

            string? observationStdout = null;
            if (index + 1 < steps.Count &&
                string.Equals(steps[index + 1].Source, "user", StringComparison.OrdinalIgnoreCase))
            {
                observationStdout = SecretRedactor.BoundAndRedact(steps[index + 1].Message, MaxFieldLength, secrets);
            }

            events.Add(new JazTraceEvent
            {
                Seq = ++seq,
                RequestId = requestId,
                InvokeId = invokeId,
                ParentInvokeId = parentInvokeId,
                ParentReplIteration = parentIteration,
                Depth = depth,
                Iteration = iteration,
                Span = "repl_exec",
                Stage = "exit",
                TimestampUtc = step.Timestamp,
                ElapsedMs = 0,
                Model = model,
                Code = redactedResponse,
                Stdout = observationStdout,
                Outcome = "completed"
            });

            conversation.Add(new TraceMessage("assistant", redactedResponse ?? string.Empty, "model"));
            previousTimestamp = step.Timestamp;
            iteration++;
        }

        if (trajectory.SubagentTrajectories is not null)
        {
            foreach (AtifDocumentDto child in trajectory.SubagentTrajectories)
            {
                FlattenAtif(child, invokeId, depth + 1, requestId, ref seq, events, visited, secrets);
            }
        }

        double totalElapsedMs = Math.Max(0, Math.Round((ended - started).TotalMilliseconds, 2));
        AtifOutcomeDto? outcome = trajectory.Extra?.Outcome;
        events.Add(new JazTraceEvent
        {
            Seq = ++seq,
            RequestId = requestId,
            InvokeId = invokeId,
            ParentInvokeId = parentInvokeId,
            ParentReplIteration = parentIteration,
            Depth = depth,
            Span = "invoke",
            Stage = "exit",
            TimestampUtc = ended,
            ElapsedMs = totalElapsedMs,
            Model = model,
            PromptTokens = trajectory.FinalMetrics?.TotalPromptTokens,
            CompletionTokens = trajectory.FinalMetrics?.TotalCompletionTokens,
            CachedTokens = trajectory.FinalMetrics?.TotalCachedTokens,
            CostUsd = trajectory.FinalMetrics?.TotalCostUsd,
            Outcome = outcome?.Type ?? "completed",
            ReturnValue = SecretRedactor.BoundAndRedact(outcome?.Result, MaxFieldLength, secrets),
            Exception = SecretRedactor.BoundAndRedact(outcome?.Exception, MaxFieldLength, secrets)
        });
    }

    private static bool LooksLikeAtifJson(string trimmed) =>
        trimmed.StartsWith('{') &&
        (trimmed.Contains("\"schema_version\"", StringComparison.Ordinal) ||
         trimmed.Contains("\"subagent_trajectories\"", StringComparison.Ordinal));

    private static string? SanitizeParent(
        string invokeId,
        string? parentId,
        Dictionary<string, (string? ParentId, int Depth, string? Model)> invokeInfo)
    {
        if (string.IsNullOrWhiteSpace(parentId) ||
            string.Equals(parentId, invokeId, StringComparison.Ordinal))
        {
            return null;
        }

        string? cursor = parentId;
        HashSet<string> seen = new(StringComparer.Ordinal) { invokeId };
        while (cursor is not null)
        {
            if (!seen.Add(cursor))
            {
                return null;
            }

            cursor = invokeInfo.TryGetValue(cursor, out var info) ? info.ParentId : null;
        }

        return parentId;
    }
}
