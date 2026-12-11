using System.Text;

namespace Jaz;

internal sealed class FoundryAuthContext
{
    private readonly string? _apiKey;
    private readonly string? _bearerToken;

    private FoundryAuthContext(string? apiKey, string? bearerToken)
    {
        _apiKey = apiKey;
        _bearerToken = bearerToken;
    }

    internal static FoundryAuthContext ForApiKey(string apiKey) =>
        new(apiKey, bearerToken: null);

    internal static FoundryAuthContext ForBearerToken(string bearerToken) =>
        new(apiKey: null, bearerToken);

    internal string Redact(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        string redacted = RedactBearerValues(value);
        if (!string.IsNullOrEmpty(_apiKey))
        {
            redacted = redacted.Replace(_apiKey, "[REDACTED]", StringComparison.Ordinal);
        }

        if (!string.IsNullOrEmpty(_bearerToken))
        {
            redacted = redacted.Replace(_bearerToken, "[REDACTED]", StringComparison.Ordinal);
        }

        return redacted;
    }

    public override string ToString() => "<FoundryAuthContext: redacted>";

    private static string RedactBearerValues(string value)
    {
        const string bearerPrefix = "bearer ";
        int sourceIndex = 0;
        while (sourceIndex < value.Length)
        {
            int prefixIndex = value.IndexOf(
                bearerPrefix,
                sourceIndex,
                StringComparison.OrdinalIgnoreCase);
            if (prefixIndex < 0)
            {
                break;
            }

            int tokenStart = prefixIndex + bearerPrefix.Length;
            int tokenEnd = tokenStart;
            while (tokenEnd < value.Length && !IsTokenDelimiter(value[tokenEnd]))
            {
                tokenEnd++;
            }

            if (tokenEnd == tokenStart)
            {
                sourceIndex = tokenStart;
                continue;
            }

            int removedLength = tokenEnd - tokenStart;
            StringBuilder builder = new(value, value.Length + "[REDACTED]".Length);
            builder.Remove(tokenStart, removedLength);
            builder.Insert(tokenStart, "[REDACTED]");
            int newTokenEnd = tokenStart + "[REDACTED]".Length;
            value = builder.ToString();
            sourceIndex = newTokenEnd;
        }

        return value;
    }

    private static bool IsTokenDelimiter(char character) =>
        char.IsWhiteSpace(character) ||
        character is '[' or '"' or '\'' or ',' or ';' or '&' or '}' or ']' or ')';
}
