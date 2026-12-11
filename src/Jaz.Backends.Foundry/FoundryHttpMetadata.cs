using System.Globalization;
using System.Net.Http.Headers;

namespace Jaz;

internal sealed class FoundryHttpMetadata
{
    private FoundryHttpMetadata(
        IReadOnlyDictionary<string, string> headers,
        string? requestId,
        TimeSpan? retryAfter,
        bool? shouldRetry)
    {
        Headers = headers;
        RequestId = requestId;
        RetryAfter = retryAfter;
        ShouldRetry = shouldRetry;
    }

    internal IReadOnlyDictionary<string, string> Headers { get; }

    internal string? RequestId { get; }

    internal TimeSpan? RetryAfter { get; }

    internal bool? ShouldRetry { get; }

    internal static FoundryHttpMetadata Capture(
        HttpResponseMessage response,
        FoundryAuthContext auth)
    {
        Dictionary<string, string> rawHeaders = new(StringComparer.OrdinalIgnoreCase);
        AddHeaders(rawHeaders, response.Headers);
        if (response.Content is not null)
        {
            AddHeaders(rawHeaders, response.Content.Headers);
        }

        Dictionary<string, string> safeHeaders = new(StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<string, string> header in rawHeaders)
        {
            safeHeaders[header.Key] = IsSensitiveHeader(header.Key)
                ? "[REDACTED]"
                : auth.Redact(header.Value);
        }

        rawHeaders.TryGetValue("x-request-id", out string? requestId);
        requestId ??= rawHeaders.GetValueOrDefault("request-id");
        if (requestId is not null)
        {
            requestId = auth.Redact(requestId);
        }

        return new FoundryHttpMetadata(
            safeHeaders,
            requestId,
            ParseRetryAfter(rawHeaders),
            ParseShouldRetry(rawHeaders));
    }

    private static void AddHeaders(
        Dictionary<string, string> destination,
        HttpHeaders headers)
    {
        foreach (KeyValuePair<string, IEnumerable<string>> header in headers)
        {
            string value = string.Join(", ", header.Value);
            if (destination.TryGetValue(header.Key, out string? existing))
            {
                destination[header.Key] = existing + ", " + value;
            }
            else
            {
                destination.Add(header.Key, value);
            }
        }
    }

    private static TimeSpan? ParseRetryAfter(IReadOnlyDictionary<string, string> headers)
    {
        if (headers.TryGetValue("Retry-After", out string? retryAfter))
        {
            TimeSpan? result = ParseSecondsOrDate(retryAfter);
            if (result is not null)
            {
                return result;
            }
        }

        if (headers.TryGetValue("Retry-After-Ms", out string? retryAfterMilliseconds))
        {
            TimeSpan? result = ParseMilliseconds(retryAfterMilliseconds);
            if (result is not null)
            {
                return result;
            }
        }

        if (headers.TryGetValue("x-ms-retry-after-ms", out string? azureRetryAfterMilliseconds))
        {
            return ParseMilliseconds(azureRetryAfterMilliseconds);
        }

        return null;
    }

    private static TimeSpan? ParseSecondsOrDate(string value)
    {
        if (double.TryParse(
                value.Trim(),
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out double seconds) &&
            double.IsFinite(seconds) &&
            seconds >= 0 &&
            seconds <= TimeSpan.MaxValue.TotalSeconds)
        {
            return TimeSpan.FromSeconds(seconds);
        }

        if (DateTimeOffset.TryParseExact(
                value.Trim(),
                "r",
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out DateTimeOffset retryAt))
        {
            DateTimeOffset now = DateTimeOffset.UtcNow;
            return retryAt <= now ? TimeSpan.Zero : retryAt - now;
        }

        return null;
    }

    private static TimeSpan? ParseMilliseconds(string value)
    {
        string firstValue = value.Split(',', StringSplitOptions.TrimEntries)[0];
        if (!double.TryParse(
                firstValue,
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out double milliseconds) ||
            !double.IsFinite(milliseconds) ||
            milliseconds < 0 ||
            milliseconds > TimeSpan.MaxValue.TotalMilliseconds)
        {
            return null;
        }

        return TimeSpan.FromMilliseconds(milliseconds);
    }

    private static bool? ParseShouldRetry(IReadOnlyDictionary<string, string> headers)
    {
        if (!headers.TryGetValue("x-should-retry", out string? value))
        {
            return null;
        }

        return value.Trim().ToLowerInvariant() switch
        {
            "true" or "1" or "yes" => true,
            "false" or "0" or "no" => false,
            _ => null
        };
    }

    private static bool IsSensitiveHeader(string name) =>
        name.Equals("Authorization", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("api-key", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("token", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("secret", StringComparison.OrdinalIgnoreCase);
}
