namespace Jaz;

internal static class CopilotExceptionMapper
{
    private static readonly HashSet<string> ContextCodes =
    [
        "context_length_exceeded",
        "model_max_prompt_tokens_exceeded"
    ];

    private static readonly HashSet<string> PolicyCodes =
    [
        "bio_policy",
        "content_filter",
        "content_policy_violation",
        "cyber_policy",
        "misalignment_policy_violation"
    ];

    private static readonly HashSet<string> QuotaCodes =
    [
        "ai_credit_soft_cap_exhausted",
        "billing_not_configured",
        "quota_exceeded",
        "session_quota_exceeded",
        "user_weekly_rate_limited"
    ];

    private static readonly HashSet<string> ResendReasons =
    [
        "api_error",
        "rate_limit",
        "streaming_error",
        "transient_auth_error"
    ];

    private static readonly string[] ContextMarkers =
    [
        "context length",
        "context_length",
        "model_max_prompt_tokens_exceeded",
        "token count of",
        "prompt is too long",
        "input is too long"
    ];

    public static bool IsResendReason(string? reason) =>
        reason is not null && ResendReasons.Contains(reason);

    public static LlmException Map(
        CopilotSessionError error,
        bool sessionHasHistory,
        bool runtimeResent,
        Exception? innerException = null)
    {
        string messageText = error.Message ?? string.Empty;
        string message = $"Copilot runtime error ({error.ErrorType ?? "unknown"}): {messageText}";
        string? code = error.ProviderErrorCode ?? error.ErrorCode;
        string? requestId = error.ProviderCallId ?? error.ServiceRequestId;
        TimeSpan? retryAfter = GetRetryAfter(error.RetryAfterSeconds);
        bool? isRetryable = runtimeResent ? false : null;

        if (IsContextError(error, messageText)
            || IsKnownCode(error, ContextCodes))
        {
            return new ContextWindowExceededException(
                message,
                error.StatusCode,
                bodyText: messageText,
                code: code,
                requestId: requestId,
                retryAfter: retryAfter,
                isRetryable: isRetryable,
                innerException: innerException);
        }

        if (error.PolicyBlocked
            || Equals(error.ErrorType, "policy")
            || IsKnownCode(error, PolicyCodes))
        {
            return new ContentPolicyViolationException(
                message,
                error.StatusCode,
                bodyText: messageText,
                code: code,
                requestId: requestId,
                retryAfter: retryAfter,
                isRetryable: isRetryable,
                innerException: innerException);
        }

        if (IsKnownCode(error, "session_quota_exceeded") && sessionHasHistory)
        {
            return new RateLimitException(
                message,
                error.StatusCode,
                bodyText: messageText,
                code: code,
                requestId: requestId,
                retryAfter: retryAfter,
                isRetryable: isRetryable,
                innerException: innerException);
        }

        if (IsKnownCode(error, QuotaCodes))
        {
            return new QuotaExceededException(
                message,
                error.StatusCode,
                bodyText: messageText,
                code: code,
                requestId: requestId,
                retryAfter: retryAfter,
                isRetryable: isRetryable,
                innerException: innerException);
        }

        if (IsKnownCode(error, "model_not_found"))
        {
            return new NotFoundException(
                message,
                error.StatusCode,
                bodyText: messageText,
                code: code,
                requestId: requestId,
                retryAfter: retryAfter,
                isRetryable: isRetryable,
                innerException: innerException);
        }

        return error.StatusCode switch
        {
            (>= 300 and <= 399) or 404 => NewNotFound(
                error, message, messageText, code, requestId, retryAfter, isRetryable, innerException),
            401 => new AuthenticationException(
                message, error.StatusCode, bodyText: messageText, code: code, requestId: requestId,
                retryAfter: retryAfter, isRetryable: isRetryable, innerException: innerException),
            402 => new QuotaExceededException(
                message, error.StatusCode, bodyText: messageText, code: code, requestId: requestId,
                retryAfter: retryAfter, isRetryable: isRetryable, innerException: innerException),
            403 => new PermissionDeniedException(
                message, error.StatusCode, bodyText: messageText, code: code, requestId: requestId,
                retryAfter: retryAfter, isRetryable: isRetryable, innerException: innerException),
            408 or 409 or 499 => new ServerException(
                message, error.StatusCode, bodyText: messageText, code: code, requestId: requestId,
                retryAfter: retryAfter, isRetryable: isRetryable, innerException: innerException),
            413 => new ContextWindowExceededException(
                message, error.StatusCode, bodyText: messageText, code: code, requestId: requestId,
                retryAfter: retryAfter, isRetryable: isRetryable, innerException: innerException),
            429 => new RateLimitException(
                message, error.StatusCode, bodyText: messageText, code: code, requestId: requestId,
                retryAfter: retryAfter, isRetryable: isRetryable, innerException: innerException),
            529 => new OverloadedException(
                message, error.StatusCode, bodyText: messageText, code: code, requestId: requestId,
                retryAfter: retryAfter, isRetryable: isRetryable, innerException: innerException),
            >= 500 and <= 599 => new InternalServerException(
                message, error.StatusCode, bodyText: messageText, code: code, requestId: requestId,
                retryAfter: retryAfter, isRetryable: isRetryable, innerException: innerException),
            >= 400 and <= 499 => new BadRequestException(
                message, error.StatusCode, bodyText: messageText, code: code, requestId: requestId,
                retryAfter: retryAfter, isRetryable: isRetryable, innerException: innerException),
            _ => MapWithoutStatus(error, message, messageText, code, requestId, retryAfter, isRetryable, innerException)
        };
    }

    private static LlmException MapWithoutStatus(
        CopilotSessionError error,
        string message,
        string messageText,
        string? code,
        string? requestId,
        TimeSpan? retryAfter,
        bool? isRetryable,
        Exception? innerException) =>
        error.ErrorType switch
        {
            "authentication" => new AuthenticationException(
                message, error.StatusCode, bodyText: messageText, code: code, requestId: requestId,
                retryAfter: retryAfter, isRetryable: isRetryable, innerException: innerException),
            "authorization" => new PermissionDeniedException(
                message, error.StatusCode, bodyText: messageText, code: code, requestId: requestId,
                retryAfter: retryAfter, isRetryable: isRetryable, innerException: innerException),
            "quota" => new QuotaExceededException(
                message, error.StatusCode, bodyText: messageText, code: code, requestId: requestId,
                retryAfter: retryAfter, isRetryable: isRetryable, innerException: innerException),
            "rate_limit" => new RateLimitException(
                message, error.StatusCode, bodyText: messageText, code: code, requestId: requestId,
                retryAfter: retryAfter, isRetryable: isRetryable, innerException: innerException),
            _ => error.Remediation switch
            {
                "sign_in" => new AuthenticationException(
                    message, error.StatusCode, bodyText: messageText, code: code, requestId: requestId,
                    retryAfter: retryAfter, isRetryable: isRetryable, innerException: innerException),
                "switch_account" => new PermissionDeniedException(
                    message, error.StatusCode, bodyText: messageText, code: code, requestId: requestId,
                    retryAfter: retryAfter, isRetryable: isRetryable, innerException: innerException),
                _ => new ServerException(
                    message, error.StatusCode, bodyText: messageText, code: code, requestId: requestId,
                    retryAfter: retryAfter, isRetryable: isRetryable, innerException: innerException)
            }
        };

    private static NotFoundException NewNotFound(
        CopilotSessionError error,
        string message,
        string messageText,
        string? code,
        string? requestId,
        TimeSpan? retryAfter,
        bool? isRetryable,
        Exception? innerException) =>
        new(
            message,
            error.StatusCode,
            bodyText: messageText,
            code: code,
            requestId: requestId,
            retryAfter: retryAfter,
            isRetryable: isRetryable,
            innerException: innerException);

    private static bool IsContextError(CopilotSessionError error, string message)
    {
        if (Equals(error.ErrorType, "context_limit") || error.StatusCode == 413)
        {
            return true;
        }

        if (error.StatusCode is null
            && message.StartsWith(
                "The provider rejected the prompt as too long",
                StringComparison.Ordinal))
        {
            return true;
        }

        if (error.StatusCode != 400)
        {
            return false;
        }

        string lower = message.ToLowerInvariant();
        return ContextMarkers.Any(lower.Contains);
    }

    private static bool IsKnownCode(CopilotSessionError error, HashSet<string> codes) =>
        (error.ErrorCode is not null && codes.Contains(error.ErrorCode))
        || (error.ProviderErrorCode is not null && codes.Contains(error.ProviderErrorCode));

    private static bool IsKnownCode(CopilotSessionError error, string code) =>
        string.Equals(error.ErrorCode, code, StringComparison.Ordinal)
        || string.Equals(error.ProviderErrorCode, code, StringComparison.Ordinal);

    private static TimeSpan? GetRetryAfter(double? seconds)
    {
        if (seconds is not
            { } value
            || !double.IsFinite(value)
            || value < 0
            || value > TimeSpan.MaxValue.TotalSeconds)
        {
            return null;
        }

        return TimeSpan.FromSeconds(value);
    }

    private static bool Equals(string? actual, string expected) =>
        string.Equals(actual, expected, StringComparison.Ordinal);
}
