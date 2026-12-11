using System.Text.Json;

namespace Jaz;

internal static class FoundryResponses
{
    internal static LlmResponse Parse(
        HttpResponseMessage response,
        byte[] responseBody,
        FoundryAuthContext auth)
    {
        FoundrySafeBody body = FoundrySafeBody.Create(responseBody, auth);
        if (body.TextBytes.Length == 0 || body.Element is null)
        {
            throw FoundryHttpErrors.ResponseValidation(
                response,
                responseBody,
                auth,
                "the body is empty or is not valid JSON");
        }

        FoundryChatResponse completion;
        try
        {
            completion = JsonSerializer.Deserialize(
                body.TextBytes,
                FoundryJsonContext.Default.FoundryChatResponse) ??
                throw FoundryHttpErrors.ResponseValidation(
                    response,
                    responseBody,
                    auth,
                    "the body is null");
        }
        catch (JsonException)
        {
            throw FoundryHttpErrors.ResponseValidation(
                response,
                responseBody,
                auth,
                "the JSON does not match the chat completion contract");
        }

        FoundryChatChoice[]? choices = completion.Choices;
        if (choices is null || choices.Length == 0)
        {
            throw FoundryHttpErrors.ResponseValidation(
                response,
                responseBody,
                auth,
                "the choices array is empty");
        }

        FoundryChatChoice choice = choices[0];
        if (choice.FinishReason?.Equals(
                "content_filter",
                StringComparison.OrdinalIgnoreCase) == true)
        {
            throw FoundryHttpErrors.ContentPolicy(response, responseBody, auth);
        }

        FoundryResponseMessage? message = choice.Message;
        if (message is null)
        {
            throw FoundryHttpErrors.ResponseValidation(
                response,
                responseBody,
                auth,
                "the first choice does not contain a message");
        }

        if (message.ToolCalls is { Length: > 0 })
        {
            throw FoundryHttpErrors.ResponseValidation(
                response,
                responseBody,
                auth,
                "the response contains tool calls");
        }

        if (message.Content is null)
        {
            string reason = message.Refusal is not null
                ? "the response contains only a refusal"
                : "the first message does not contain content";
            throw FoundryHttpErrors.ResponseValidation(
                response,
                responseBody,
                auth,
                reason);
        }

        long? promptTokens = completion.Usage?.PromptTokens ??
            completion.Usage?.InputTokens;
        long? completionTokens = completion.Usage?.CompletionTokens ??
            completion.Usage?.OutputTokens;
        long? cachedTokens = completion.Usage?.PromptTokenDetails?.CachedTokens ??
            completion.Usage?.CachedPromptTokens ??
            completion.Usage?.CachedTokens;

        Dictionary<string, JsonElement> extra = new(StringComparer.Ordinal);
        if (choice.FinishReason is not null)
        {
            extra["finish_reason"] = JsonSerializer.SerializeToElement(
                choice.FinishReason,
                FoundryJsonContext.Default.String);
        }

        if (completion.Usage?.CompletionTokenDetails?.ReasoningTokens is long reasoningTokens)
        {
            extra["reasoning_tokens"] = JsonSerializer.SerializeToElement(
                reasoningTokens,
                FoundryJsonContext.Default.Int64);
        }

        return new LlmResponse(
            message.Content,
            promptTokens,
            completionTokens,
            cachedTokens,
            costUsd: null,
            extra,
            body.Element);
    }
}
