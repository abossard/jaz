using System.Text.Json;
using System.Text.Json.Serialization;

namespace Jaz;

internal sealed class FoundryChatRequest
{
    [JsonPropertyName("messages")]
    public FoundryChatMessage[] Messages { get; init; } = [];

    [JsonPropertyName("model")]
    public string? Model { get; init; }

    [JsonPropertyName("stream")]
    public bool Stream { get; init; }

    [JsonPropertyName("reasoning_effort")]
    public string? ReasoningEffort { get; init; }

    [JsonPropertyName("temperature")]
    public double? Temperature { get; init; }

    [JsonPropertyName("top_p")]
    public double? TopP { get; init; }

    [JsonPropertyName("max_completion_tokens")]
    public int? MaxCompletionTokens { get; init; }
}

internal sealed class FoundryChatMessage
{
    [JsonPropertyName("role")]
    public string Role { get; init; } = string.Empty;

    [JsonPropertyName("content")]
    public string? Content { get; init; }
}

internal sealed class FoundryChatResponse
{
    [JsonPropertyName("choices")]
    public FoundryChatChoice[]? Choices { get; init; }

    [JsonPropertyName("usage")]
    public FoundryUsage? Usage { get; init; }
}

internal sealed class FoundryChatChoice
{
    [JsonPropertyName("message")]
    public FoundryResponseMessage? Message { get; init; }

    [JsonPropertyName("finish_reason")]
    public string? FinishReason { get; init; }
}

internal sealed class FoundryResponseMessage
{
    [JsonPropertyName("content")]
    public string? Content { get; init; }

    [JsonPropertyName("refusal")]
    public string? Refusal { get; init; }

    [JsonPropertyName("tool_calls")]
    public FoundryToolCall[]? ToolCalls { get; init; }
}

internal sealed class FoundryToolCall
{
    [JsonPropertyName("id")]
    public string? Id { get; init; }

    [JsonPropertyName("type")]
    public string? Type { get; init; }

    [JsonPropertyName("function")]
    public JsonElement Function { get; init; }
}

internal sealed class FoundryUsage
{
    [JsonPropertyName("prompt_tokens")]
    public long? PromptTokens { get; init; }

    [JsonPropertyName("completion_tokens")]
    public long? CompletionTokens { get; init; }

    [JsonPropertyName("input_tokens")]
    public long? InputTokens { get; init; }

    [JsonPropertyName("output_tokens")]
    public long? OutputTokens { get; init; }

    [JsonPropertyName("cached_tokens")]
    public long? CachedTokens { get; init; }

    [JsonPropertyName("cached_prompt_tokens")]
    public long? CachedPromptTokens { get; init; }

    [JsonPropertyName("prompt_tokens_details")]
    public FoundryPromptTokenDetails? PromptTokenDetails { get; init; }

    [JsonPropertyName("completion_tokens_details")]
    public FoundryCompletionTokenDetails? CompletionTokenDetails { get; init; }
}

internal sealed class FoundryPromptTokenDetails
{
    [JsonPropertyName("cached_tokens")]
    public long? CachedTokens { get; init; }
}

internal sealed class FoundryCompletionTokenDetails
{
    [JsonPropertyName("reasoning_tokens")]
    public long? ReasoningTokens { get; init; }
}

internal sealed class FoundryErrorEnvelope
{
    [JsonPropertyName("error")]
    public FoundryProviderError? Error { get; init; }
}

internal sealed class FoundryProviderError
{
    [JsonPropertyName("message")]
    public string? Message { get; init; }

    [JsonPropertyName("code")]
    public JsonElement Code { get; init; }

    [JsonPropertyName("type")]
    public string? Type { get; init; }
}

internal sealed class FoundryModelList
{
    [JsonPropertyName("data")]
    public FoundryModel[]? Data { get; init; }

    [JsonPropertyName("object")]
    public string? Object { get; init; }
}

internal sealed class FoundryModel
{
    [JsonPropertyName("id")]
    public string? Id { get; init; }

    [JsonPropertyName("object")]
    public string? Object { get; init; }

    [JsonPropertyName("created")]
    public long? Created { get; init; }

    [JsonPropertyName("owned_by")]
    public string? OwnedBy { get; init; }
}
