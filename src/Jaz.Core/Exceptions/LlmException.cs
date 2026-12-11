using System.Text.Json;

namespace Jaz;

public enum LlmFailureKind
{
    Unknown,
    RateLimit,
    QuotaExceeded,
    Authentication,
    NotFound,
    PermissionDenied,
    BadRequest,
    UnsupportedParams,
    ContextWindowExceeded,
    ContentPolicyViolation,
    Server,
    InternalServer,
    Overloaded,
    ResponseValidation,
    Connection,
    Timeout,
    RequestAborted
}

public class LlmException : JazException
{
    public LlmException(
        string message,
        int? httpStatus = null,
        JsonElement? body = null,
        string? bodyText = null,
        IReadOnlyDictionary<string, string>? headers = null,
        string? code = null,
        string? requestId = null,
        TimeSpan? retryAfter = null,
        bool? isRetryable = null,
        Exception? innerException = null)
        : base(message, innerException)
    {
        HttpStatus = httpStatus;
        Body = body?.Clone();
        BodyText = bodyText;
        Headers = new System.Collections.ObjectModel.ReadOnlyDictionary<string, string>(
            new Dictionary<string, string>(headers ?? new Dictionary<string, string>(), StringComparer.OrdinalIgnoreCase));
        Code = code;
        RequestId = requestId;
        RetryAfter = retryAfter;
        IsRetryable = isRetryable;
    }

    public int? HttpStatus { get; }

    public JsonElement? Body { get; }

    public string? BodyText { get; }

    public IReadOnlyDictionary<string, string> Headers { get; }

    public string? Code { get; }

    public string? RequestId { get; }

    public TimeSpan? RetryAfter { get; }

    public bool? IsRetryable { get; }

    public virtual LlmFailureKind FailureKind => LlmFailureKind.Unknown;
}

public class RateLimitException : LlmException
{
    public RateLimitException(string message, int? httpStatus = 429, JsonElement? body = null, string? bodyText = null, IReadOnlyDictionary<string, string>? headers = null, string? code = null, string? requestId = null, TimeSpan? retryAfter = null, bool? isRetryable = null, Exception? innerException = null)
        : base(message, httpStatus, body, bodyText, headers, code, requestId, retryAfter, isRetryable, innerException)
    {
    }

    public override LlmFailureKind FailureKind => LlmFailureKind.RateLimit;
}

public class QuotaExceededException : LlmException
{
    public QuotaExceededException(string message, int? httpStatus = 429, JsonElement? body = null, string? bodyText = null, IReadOnlyDictionary<string, string>? headers = null, string? code = null, string? requestId = null, TimeSpan? retryAfter = null, bool? isRetryable = null, Exception? innerException = null)
        : base(message, httpStatus, body, bodyText, headers, code, requestId, retryAfter, isRetryable, innerException)
    {
    }

    public override LlmFailureKind FailureKind => LlmFailureKind.QuotaExceeded;
}

public class AuthenticationException : LlmException
{
    public AuthenticationException(string message, int? httpStatus = 401, JsonElement? body = null, string? bodyText = null, IReadOnlyDictionary<string, string>? headers = null, string? code = null, string? requestId = null, TimeSpan? retryAfter = null, bool? isRetryable = null, Exception? innerException = null)
        : base(message, httpStatus, body, bodyText, headers, code, requestId, retryAfter, isRetryable, innerException)
    {
    }

    public override LlmFailureKind FailureKind => LlmFailureKind.Authentication;
}

public class NotFoundException : LlmException
{
    public NotFoundException(string message, int? httpStatus = 404, JsonElement? body = null, string? bodyText = null, IReadOnlyDictionary<string, string>? headers = null, string? code = null, string? requestId = null, TimeSpan? retryAfter = null, bool? isRetryable = null, Exception? innerException = null)
        : base(message, httpStatus, body, bodyText, headers, code, requestId, retryAfter, isRetryable, innerException)
    {
    }

    public override LlmFailureKind FailureKind => LlmFailureKind.NotFound;
}

public class PermissionDeniedException : LlmException
{
    public PermissionDeniedException(string message, int? httpStatus = 403, JsonElement? body = null, string? bodyText = null, IReadOnlyDictionary<string, string>? headers = null, string? code = null, string? requestId = null, TimeSpan? retryAfter = null, bool? isRetryable = null, Exception? innerException = null)
        : base(message, httpStatus, body, bodyText, headers, code, requestId, retryAfter, isRetryable, innerException)
    {
    }

    public override LlmFailureKind FailureKind => LlmFailureKind.PermissionDenied;
}

public class BadRequestException : LlmException
{
    public BadRequestException(string message, int? httpStatus = 400, JsonElement? body = null, string? bodyText = null, IReadOnlyDictionary<string, string>? headers = null, string? code = null, string? requestId = null, TimeSpan? retryAfter = null, bool? isRetryable = null, Exception? innerException = null)
        : base(message, httpStatus, body, bodyText, headers, code, requestId, retryAfter, isRetryable, innerException)
    {
    }

    public override LlmFailureKind FailureKind => LlmFailureKind.BadRequest;
}

public sealed class UnsupportedParamsException : BadRequestException
{
    public UnsupportedParamsException(string message, int? httpStatus = 400, JsonElement? body = null, string? bodyText = null, IReadOnlyDictionary<string, string>? headers = null, string? code = null, string? requestId = null, TimeSpan? retryAfter = null, bool? isRetryable = null, Exception? innerException = null)
        : base(message, httpStatus, body, bodyText, headers, code, requestId, retryAfter, isRetryable, innerException)
    {
    }

    public override LlmFailureKind FailureKind => LlmFailureKind.UnsupportedParams;
}

public sealed class ContextWindowExceededException : BadRequestException
{
    public ContextWindowExceededException(string message, int? httpStatus = 413, JsonElement? body = null, string? bodyText = null, IReadOnlyDictionary<string, string>? headers = null, string? code = null, string? requestId = null, TimeSpan? retryAfter = null, bool? isRetryable = null, Exception? innerException = null)
        : base(message, httpStatus, body, bodyText, headers, code, requestId, retryAfter, isRetryable, innerException)
    {
    }

    public override LlmFailureKind FailureKind => LlmFailureKind.ContextWindowExceeded;
}

public sealed class ContentPolicyViolationException : BadRequestException
{
    public ContentPolicyViolationException(string message, int? httpStatus = 400, JsonElement? body = null, string? bodyText = null, IReadOnlyDictionary<string, string>? headers = null, string? code = null, string? requestId = null, TimeSpan? retryAfter = null, bool? isRetryable = null, Exception? innerException = null)
        : base(message, httpStatus, body, bodyText, headers, code, requestId, retryAfter, isRetryable, innerException)
    {
    }

    public override LlmFailureKind FailureKind => LlmFailureKind.ContentPolicyViolation;
}

public class ServerException : LlmException
{
    public ServerException(string message, int? httpStatus = 500, JsonElement? body = null, string? bodyText = null, IReadOnlyDictionary<string, string>? headers = null, string? code = null, string? requestId = null, TimeSpan? retryAfter = null, bool? isRetryable = true, Exception? innerException = null)
        : base(message, httpStatus, body, bodyText, headers, code, requestId, retryAfter, isRetryable, innerException)
    {
    }

    public override LlmFailureKind FailureKind => LlmFailureKind.Server;
}

public sealed class InternalServerException : ServerException
{
    public InternalServerException(string message, int? httpStatus = 500, JsonElement? body = null, string? bodyText = null, IReadOnlyDictionary<string, string>? headers = null, string? code = null, string? requestId = null, TimeSpan? retryAfter = null, bool? isRetryable = true, Exception? innerException = null)
        : base(message, httpStatus, body, bodyText, headers, code, requestId, retryAfter, isRetryable, innerException)
    {
    }

    public override LlmFailureKind FailureKind => LlmFailureKind.InternalServer;
}

public sealed class OverloadedException : ServerException
{
    public OverloadedException(string message, int? httpStatus = 529, JsonElement? body = null, string? bodyText = null, IReadOnlyDictionary<string, string>? headers = null, string? code = null, string? requestId = null, TimeSpan? retryAfter = null, bool? isRetryable = true, Exception? innerException = null)
        : base(message, httpStatus, body, bodyText, headers, code, requestId, retryAfter, isRetryable, innerException)
    {
    }

    public override LlmFailureKind FailureKind => LlmFailureKind.Overloaded;
}

public sealed class ApiResponseValidationException : LlmException
{
    public ApiResponseValidationException(string message, int? httpStatus = null, JsonElement? body = null, string? bodyText = null, IReadOnlyDictionary<string, string>? headers = null, string? code = null, string? requestId = null, TimeSpan? retryAfter = null, bool? isRetryable = true, Exception? innerException = null)
        : base(message, httpStatus, body, bodyText, headers, code, requestId, retryAfter, isRetryable, innerException)
    {
    }

    public override LlmFailureKind FailureKind => LlmFailureKind.ResponseValidation;
}

public class ApiConnectionException : LlmException
{
    public ApiConnectionException(string message, int? httpStatus = null, JsonElement? body = null, string? bodyText = null, IReadOnlyDictionary<string, string>? headers = null, string? code = null, string? requestId = null, TimeSpan? retryAfter = null, bool? isRetryable = true, Exception? innerException = null)
        : base(message, httpStatus, body, bodyText, headers, code, requestId, retryAfter, isRetryable, innerException)
    {
    }

    public override LlmFailureKind FailureKind => LlmFailureKind.Connection;
}

public sealed class ApiTimeoutException : ApiConnectionException
{
    public ApiTimeoutException(string message, int? httpStatus = 408, JsonElement? body = null, string? bodyText = null, IReadOnlyDictionary<string, string>? headers = null, string? code = null, string? requestId = null, TimeSpan? retryAfter = null, bool? isRetryable = true, Exception? innerException = null)
        : base(message, httpStatus, body, bodyText, headers, code, requestId, retryAfter, isRetryable, innerException)
    {
    }

    public override LlmFailureKind FailureKind => LlmFailureKind.Timeout;
}

public sealed class RequestAbortedException : LlmException
{
    public RequestAbortedException(string message, int? httpStatus = null, JsonElement? body = null, string? bodyText = null, IReadOnlyDictionary<string, string>? headers = null, string? code = null, string? requestId = null, TimeSpan? retryAfter = null, bool? isRetryable = false, Exception? innerException = null)
        : base(message, httpStatus, body, bodyText, headers, code, requestId, retryAfter, isRetryable, innerException)
    {
    }

    public override LlmFailureKind FailureKind => LlmFailureKind.RequestAborted;
}
