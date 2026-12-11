using System.Text.Json;

namespace Jaz;

public sealed record LlmResponse
{
    public LlmResponse(
        string? content,
        long? promptTokens = null,
        long? completionTokens = null,
        long? cachedTokens = null,
        decimal? costUsd = null,
        IReadOnlyDictionary<string, JsonElement>? extra = null,
        JsonElement? rawResponse = null)
    {
        Content = content;
        PromptTokens = promptTokens;
        CompletionTokens = completionTokens;
        CachedTokens = cachedTokens;
        CostUsd = costUsd;
        Extra = new System.Collections.ObjectModel.ReadOnlyDictionary<string, JsonElement>(
            (extra ?? new Dictionary<string, JsonElement>())
            .ToDictionary(static pair => pair.Key, static pair => pair.Value.Clone(), StringComparer.Ordinal));
        RawResponse = rawResponse?.Clone();
    }

    public string? Content { get; init; }

    public long? PromptTokens { get; init; }

    public long? CompletionTokens { get; init; }

    public long? CachedTokens { get; init; }

    public decimal? CostUsd { get; init; }

    public IReadOnlyDictionary<string, JsonElement> Extra { get; init; }

    public JsonElement? RawResponse { get; init; }
}
