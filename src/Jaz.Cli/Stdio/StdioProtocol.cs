using System.Text.Json;
using System.Text.Json.Serialization;

namespace Jaz;

internal sealed record StdioIncomingMessage
{
    public string? Type { get; init; }

    public string? Id { get; init; }

    public string? Method { get; init; }

    public JsonElement? Params { get; init; }

    public JsonElement? Result { get; init; }

    public StdioError? Error { get; init; }
}

internal sealed record StdioError(
    string Code,
    string Message,
    string? Detail = null);

internal sealed record StdioResponse
{
    public string Type { get; init; } = "response";

    public string Id { get; init; } = string.Empty;

    public JsonElement? Result { get; init; }

    public StdioError? Error { get; init; }
}

internal sealed record StdioHostRequest
{
    public string Type { get; init; } = "host_request";

    public string Id { get; init; } = string.Empty;

    public string Method { get; init; } = string.Empty;

    public LmCompleteParams? Params { get; init; }
}

internal sealed record TraceMessage(
    string Role,
    string Content,
    string? Provenance = null);

internal sealed record LmCompleteParams(
    string? Model,
    string? RequestId,
    IReadOnlyList<TraceMessage> Messages);

internal sealed record LmCompleteResult(
    string Content,
    string? Model = null,
    long? PromptTokens = null,
    long? CompletionTokens = null,
    long? CachedTokens = null,
    decimal? CostUsd = null);

internal sealed record JazTraceEvent
{
    public string Type { get; init; } = "event";

    public long Seq { get; init; }

    public string RequestId { get; init; } = string.Empty;

    public string InvokeId { get; init; } = string.Empty;

    public string? ParentInvokeId { get; init; }

    public int? ParentReplIteration { get; init; }

    public int Depth { get; init; }

    public int? Iteration { get; init; }

    public string Span { get; init; } = string.Empty;

    public string Stage { get; init; } = string.Empty;

    public DateTimeOffset TimestampUtc { get; init; } = DateTimeOffset.UtcNow;

    public double ElapsedMs { get; init; }

    public string? Model { get; init; }

    public long? PromptTokens { get; init; }

    public long? CompletionTokens { get; init; }

    public long? CachedTokens { get; init; }

    public decimal? CostUsd { get; init; }

    public IReadOnlyList<TraceMessage>? Messages { get; init; }

    public string? ResponseText { get; init; }

    public string? Code { get; init; }

    public string? Stdout { get; init; }

    public string? Exception { get; init; }

    public string? Outcome { get; init; }

    public string? ReturnValue { get; init; }

    public string? Prompt { get; init; }

    public string? Target { get; init; }

    public string? ReturnType { get; init; }

    public int? RetryAttempt { get; init; }

    public double? RetryDelayMs { get; init; }

    public string? FailureKind { get; init; }
}

internal sealed record InitializeParams(
    string? ClientName = null,
    string? ClientVersion = null);

internal sealed record InitializeResult(
    string ProtocolVersion,
    string RuntimeVersion,
    string CliVersion,
    string Backend,
    string Model,
    IReadOnlyList<string> Capabilities,
    decimal? MaxCost,
    int? MaxIterations);

internal sealed record ConfigureParams(
    string? Backend = null,
    string? Model = null,
    string? Endpoint = null,
    string? ApiKey = null,
    decimal? MaxCost = null,
    int? MaxIterations = null,
    bool? ClearMaxCost = null,
    bool? ClearMaxIterations = null);

internal sealed record ConfigureResult(
    string Backend,
    string Model,
    string? Endpoint,
    decimal? MaxCost,
    int? MaxIterations);

internal sealed record ExecuteCSharpParams(string Code);

internal sealed record ExecuteCSharpResult(
    string RequestId,
    string Stdout,
    string? Value,
    string? TypeName,
    string? Error,
    double DurationMs,
    bool Succeeded);

internal sealed record InvokeAgentParams(
    string Prompt,
    string? Target = null,
    string? ReturnType = null,
    int? MaxIterations = null,
    decimal? MaxCost = null);

internal sealed record InvokeAgentResult(
    string RequestId,
    string? InvokeId,
    string? Value,
    string? TypeName,
    string? Target,
    string? ReturnType,
    string Outcome,
    string? Error,
    double DurationMs,
    int Steps,
    long PromptTokens,
    long CompletionTokens,
    long CachedTokens,
    decimal CostUsd);

internal sealed record CancelParams(string RequestId);

internal sealed record CancelResult(string RequestId, bool Cancelled);

internal sealed record ListVarsParams(int? MaxValueLength = null);

internal sealed record VariableSummary(
    string Name,
    string TypeName,
    string Preview,
    bool Truncated);

internal sealed record ListVarsResult(IReadOnlyList<VariableSummary> Variables);

internal sealed record InspectVarParams(
    string NameOrExpression,
    int? MaxLength = null);

internal sealed record InspectVarResult(
    string Name,
    string TypeName,
    string Value,
    bool Truncated,
    string? Error = null);

internal sealed record ClearConversationResult(
    bool Cleared,
    int PreservedVarCount);

internal sealed record ResetVarsResult(
    bool Reset,
    int ClearedVarCount);

internal sealed record ModelDescriptor(string Id, string Name);

internal sealed record ListModelsResult(
    string Backend,
    IReadOnlyList<ModelDescriptor> Models);

internal sealed record LoadTraceParams(
    string? Path = null,
    string? Content = null,
    string? FileName = null);

internal sealed record LoadTraceResult(
    string Path,
    string Format,
    IReadOnlyList<JazTraceEvent> Events);

internal sealed record ShutdownResult(bool ShuttingDown);

internal sealed record AtifAgentDto(
    [property: JsonPropertyName("name")] string? Name,
    [property: JsonPropertyName("version")] string? Version,
    [property: JsonPropertyName("model_name")] string? ModelName);

internal sealed record AtifMetricsDto(
    [property: JsonPropertyName("prompt_tokens")] long? PromptTokens,
    [property: JsonPropertyName("completion_tokens")] long? CompletionTokens,
    [property: JsonPropertyName("cached_tokens")] long? CachedTokens,
    [property: JsonPropertyName("cost_usd")] decimal? CostUsd);

internal sealed record AtifFinalMetricsDto(
    [property: JsonPropertyName("total_prompt_tokens")] long TotalPromptTokens,
    [property: JsonPropertyName("total_completion_tokens")] long TotalCompletionTokens,
    [property: JsonPropertyName("total_cached_tokens")] long TotalCachedTokens,
    [property: JsonPropertyName("total_cost_usd")] decimal TotalCostUsd,
    [property: JsonPropertyName("total_steps")] int TotalSteps);

internal sealed record AtifOutcomeDto(
    [property: JsonPropertyName("type")] string? Type,
    [property: JsonPropertyName("result")] string? Result,
    [property: JsonPropertyName("exception")] string? Exception);

internal sealed record AtifExtraDto(
    [property: JsonPropertyName("writer_records")] IReadOnlyList<string>? WriterRecords,
    [property: JsonPropertyName("depth")] int Depth,
    [property: JsonPropertyName("parent_repl_iteration")] int? ParentReplIteration,
    [property: JsonPropertyName("inputs")] Dictionary<string, string>? Inputs,
    [property: JsonPropertyName("scope")] Dictionary<string, string>? Scope,
    [property: JsonPropertyName("recursion_disabled")] bool RecursionDisabled,
    [property: JsonPropertyName("repl_history_withheld")] bool ReplHistoryWithheld,
    [property: JsonPropertyName("outcome")] AtifOutcomeDto? Outcome);

internal sealed record AtifStepDto(
    [property: JsonPropertyName("step_id")] int StepId,
    [property: JsonPropertyName("timestamp")] DateTimeOffset Timestamp,
    [property: JsonPropertyName("source")] string? Source,
    [property: JsonPropertyName("message")] string? Message,
    [property: JsonPropertyName("llm_call_count")] int LlmCallCount,
    [property: JsonPropertyName("metrics")] AtifMetricsDto? Metrics);

internal sealed record AtifDocumentDto(
    [property: JsonPropertyName("schema_version")] string? SchemaVersion,
    [property: JsonPropertyName("trajectory_id")] string? TrajectoryId,
    [property: JsonPropertyName("agent")] AtifAgentDto? Agent,
    [property: JsonPropertyName("steps")] IReadOnlyList<AtifStepDto>? Steps,
    [property: JsonPropertyName("final_metrics")] AtifFinalMetricsDto? FinalMetrics,
    [property: JsonPropertyName("notes")] string? Notes,
    [property: JsonPropertyName("subagent_trajectories")] IReadOnlyList<AtifDocumentDto>? SubagentTrajectories,
    [property: JsonPropertyName("extra")] AtifExtraDto? Extra);
