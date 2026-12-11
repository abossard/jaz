using System.Text.Json;

namespace Jaz;

internal static class FoundryHttpErrors
{
    internal static LlmException Create(
        HttpResponseMessage response,
        byte[] responseBody,
        FoundryAuthContext auth)
    {
        int status = (int)response.StatusCode;
        FoundryHttpMetadata metadata = FoundryHttpMetadata.Capture(response, auth);
        FoundrySafeBody body = FoundrySafeBody.Create(responseBody, auth);
        FoundryProviderError? providerError = ParseProviderError(body);
        string? code = GetCode(providerError?.Code);
        string? message = providerError?.Message;
        string providerType = providerError?.Type ?? string.Empty;
        string combined = string.Join(
            " ",
            [code ?? string.Empty, providerType, message ?? string.Empty, body.Text ?? string.Empty]);
        message = string.IsNullOrWhiteSpace(message)
            ? $"The Foundry request failed with HTTP status {status}."
            : message;

        if (status == 401)
        {
            return new AuthenticationException(
                message,
                status,
                body.Element,
                body.Text,
                metadata.Headers,
                code,
                metadata.RequestId,
                metadata.RetryAfter,
                metadata.ShouldRetry ?? false);
        }

        if (status == 403)
        {
            return new PermissionDeniedException(
                message,
                status,
                body.Element,
                body.Text,
                metadata.Headers,
                code,
                metadata.RequestId,
                metadata.RetryAfter,
                metadata.ShouldRetry ?? false);
        }

        if (status == 404)
        {
            return new NotFoundException(
                message,
                status,
                body.Element,
                body.Text,
                metadata.Headers,
                code,
                metadata.RequestId,
                metadata.RetryAfter,
                metadata.ShouldRetry ?? false);
        }

        if (status == 408 || status == 409)
        {
            return new ServerException(
                message,
                status,
                body.Element,
                body.Text,
                metadata.Headers,
                code,
                metadata.RequestId,
                metadata.RetryAfter,
                metadata.ShouldRetry ?? true);
        }

        if (status == 529)
        {
            return new OverloadedException(
                message,
                status,
                body.Element,
                body.Text,
                metadata.Headers,
                code,
                metadata.RequestId,
                metadata.RetryAfter,
                metadata.ShouldRetry ?? true);
        }

        if (status >= 500)
        {
            return new ServerException(
                message,
                status,
                body.Element,
                body.Text,
                metadata.Headers,
                code,
                metadata.RequestId,
                metadata.RetryAfter,
                metadata.ShouldRetry ?? true);
        }

        if (status == 429)
        {
            if (IsQuotaFailure(combined))
            {
                return new QuotaExceededException(
                    message,
                    status,
                    body.Element,
                    body.Text,
                    metadata.Headers,
                    code,
                    metadata.RequestId,
                    metadata.RetryAfter,
                    metadata.ShouldRetry ?? false);
            }

            return new RateLimitException(
                message,
                status,
                body.Element,
                body.Text,
                metadata.Headers,
                code,
                metadata.RequestId,
                metadata.RetryAfter,
                metadata.ShouldRetry ?? true);
        }

        if (status == 402)
        {
            if (metadata.RetryAfter is not null)
            {
                return new RateLimitException(
                    message,
                    status,
                    body.Element,
                    body.Text,
                    metadata.Headers,
                    code,
                    metadata.RequestId,
                    metadata.RetryAfter,
                    metadata.ShouldRetry ?? true);
            }

            return new QuotaExceededException(
                message,
                status,
                body.Element,
                body.Text,
                metadata.Headers,
                code,
                metadata.RequestId,
                metadata.RetryAfter,
                metadata.ShouldRetry ?? false);
        }

        if (status is >= 400 and <= 499)
        {
            if (IsContextFailure(status, combined))
            {
                return new ContextWindowExceededException(
                    message,
                    status,
                    body.Element,
                    body.Text,
                    metadata.Headers,
                    code,
                    metadata.RequestId,
                    metadata.RetryAfter,
                    metadata.ShouldRetry ?? false);
            }

            if (IsContentPolicyFailure(combined))
            {
                return new ContentPolicyViolationException(
                    message,
                    status,
                    body.Element,
                    body.Text,
                    metadata.Headers,
                    code,
                    metadata.RequestId,
                    metadata.RetryAfter,
                    metadata.ShouldRetry ?? false);
            }

            if (IsUnsupportedParameterFailure(combined))
            {
                return new UnsupportedParamsException(
                    message,
                    status,
                    body.Element,
                    body.Text,
                    metadata.Headers,
                    code,
                    metadata.RequestId,
                    metadata.RetryAfter,
                    metadata.ShouldRetry ?? false);
            }

            return new BadRequestException(
                message,
                status,
                body.Element,
                body.Text,
                metadata.Headers,
                code,
                metadata.RequestId,
                metadata.RetryAfter,
                metadata.ShouldRetry ?? false);
        }

        return new LlmException(
            message,
            status,
            body.Element,
            body.Text,
            metadata.Headers,
            code,
            metadata.RequestId,
            metadata.RetryAfter,
            metadata.ShouldRetry ?? false);
    }

    internal static ApiResponseValidationException ResponseValidation(
        HttpResponseMessage response,
        byte[] responseBody,
        FoundryAuthContext auth,
        string reason)
    {
        FoundryHttpMetadata metadata = FoundryHttpMetadata.Capture(response, auth);
        FoundrySafeBody body = FoundrySafeBody.Create(responseBody, auth);
        return new ApiResponseValidationException(
            $"The Foundry response is invalid: {reason}",
            (int)response.StatusCode,
            body.Element,
            body.Text,
            metadata.Headers,
            requestId: metadata.RequestId,
            retryAfter: metadata.RetryAfter,
            isRetryable: metadata.ShouldRetry ?? true);
    }

    internal static ContentPolicyViolationException ContentPolicy(
        HttpResponseMessage response,
        byte[] responseBody,
        FoundryAuthContext auth)
    {
        FoundryHttpMetadata metadata = FoundryHttpMetadata.Capture(response, auth);
        FoundrySafeBody body = FoundrySafeBody.Create(responseBody, auth);
        return new ContentPolicyViolationException(
            "The Foundry response was blocked by a content policy.",
            (int)response.StatusCode,
            body.Element,
            body.Text,
            metadata.Headers,
            "content_filter",
            metadata.RequestId,
            metadata.RetryAfter,
            metadata.ShouldRetry ?? false);
    }

    private static FoundryProviderError? ParseProviderError(FoundrySafeBody body)
    {
        if (body.TextBytes.Length == 0)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize(
                body.TextBytes,
                FoundryJsonContext.Default.FoundryErrorEnvelope)?.Error;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? GetCode(JsonElement? code)
    {
        if (code is not { } value)
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            _ => null
        };
    }

    private static bool IsContextFailure(int status, string combined) =>
        status == 413 ||
        ContainsAny(
            combined,
            "context_length_exceeded",
            "contextlength",
            "context_window_exceeded",
            "contextwindow",
            "context length",
            "context window",
            "maximum context",
            "max context",
            "max_tokens_exceeded",
            "maxtokensexceeded",
            "token limit",
            "too many tokens",
            "tokens exceed",
            "input too long",
            "input is too long",
            "prompt too long",
            "prompt is too long",
            "request too long",
            "request too large",
            "message is too long");

    private static bool IsContentPolicyFailure(string combined) =>
        ContainsAny(
            combined,
            "content_filter",
            "contentfilter",
            "content filter",
            "content_policy",
            "content policy",
            "policy_violation",
            "content management policy",
            "responsibleaipolicyviolation",
            "responsible ai policy",
            "jailbreak_detected",
            "policy_blocked",
            "content_safety");

    private static bool IsQuotaFailure(string combined) =>
        ContainsAny(
            combined,
            "insufficient_quota",
            "quota_exceeded",
            "quotaexceeded",
            "billing_hard_limit_reached",
            "quota exceeded",
            "insufficient quota",
            "quota_limit",
            "quotareached",
            "tokens_per_day",
            "quota");

    private static bool IsUnsupportedParameterFailure(string combined) =>
        ContainsAny(
            combined,
            "unsupported_parameter",
            "unsupportedparameter",
            "unsupported parameter",
            "unsupported_params",
            "unsupported",
            "unsupported_value",
            "unsupported value",
            "unknown parameter",
            "unknown_parameter",
            "unrecognized parameter",
            "unrecognized_request_argument");

    private static bool ContainsAny(string value, params string[] markers)
    {
        foreach (string marker in markers)
        {
            if (value.Contains(marker, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
