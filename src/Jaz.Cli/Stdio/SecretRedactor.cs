using System.Text.RegularExpressions;

namespace Jaz;

internal static partial class SecretRedactor
{
    public const string Replacement = "[REDACTED]";

    public static string? Redact(
        string? text,
        IReadOnlyCollection<string>? exactSecrets = null)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text;
        }

        string current = text;
        if (exactSecrets is not null)
        {
            foreach (string secret in exactSecrets)
            {
                if (!string.IsNullOrWhiteSpace(secret) && secret.Length >= 4)
                {
                    current = current.Replace(secret, Replacement, StringComparison.Ordinal);
                }
            }
        }

        current = AuthorizationHeaderRegex().Replace(current, "$1" + Replacement);
        current = JsonAuthorizationRegex().Replace(current, "$1" + Replacement + "$3");
        current = BearerTokenRegex().Replace(current, "Bearer " + Replacement);
        current = JsonApiKeyRegex().Replace(current, "$1" + Replacement + "$3");
        current = KeyValueSecretRegex().Replace(current, "$1" + Replacement);
        current = KnownTokenPrefixRegex().Replace(current, Replacement);
        current = JwtTokenRegex().Replace(current, Replacement);
        return current;
    }

    public static string RedactRequired(
        string text,
        IReadOnlyCollection<string>? exactSecrets = null) =>
        Redact(text, exactSecrets) ?? string.Empty;

    public static string? BoundAndRedact(
        string? text,
        int maxLength,
        IReadOnlyCollection<string>? exactSecrets = null)
    {
        if (text is null)
        {
            return null;
        }

        string redacted = RedactRequired(text, exactSecrets);
        return Bound(redacted, maxLength);
    }

    public static string Bound(string text, int maxLength)
    {
        if (maxLength <= 0 || text.Length <= maxLength)
        {
            return text;
        }

        int head = maxLength / 2;
        int tail = maxLength - head;
        if (head > 0 && char.IsHighSurrogate(text[head - 1]))
        {
            head--;
        }

        int tailStart = text.Length - tail;
        if (tailStart < text.Length && char.IsLowSurrogate(text[tailStart]))
        {
            tailStart++;
        }

        int omitted = Math.Max(0, tailStart - head);
        if (omitted == 0)
        {
            return text;
        }

        return string.Concat(
            text.AsSpan(0, head),
            $"[...{omitted} characters omitted...]",
            text.AsSpan(tailStart));
    }

    public static IReadOnlyList<string> CollectEnvironmentSecrets()
    {
        string[] names =
        [
            "FOUNDRY_API_KEY",
            "AZURE_AI_FOUNDRY_API_KEY",
            "AZURE_OPENAI_API_KEY",
            "OPENAI_API_KEY",
            "ANTHROPIC_API_KEY",
            "GITHUB_TOKEN",
            "GH_TOKEN",
            "COPILOT_GITHUB_TOKEN"
        ];
        List<string> secrets = [];
        foreach (string name in names)
        {
            string? value = Environment.GetEnvironmentVariable(name);
            if (!string.IsNullOrWhiteSpace(value) && value.Length >= 4)
            {
                secrets.Add(value);
            }
        }

        return secrets;
    }

    [GeneratedRegex(
        @"(?i)(authorization\s*[:=]\s*(?:bearer|basic|token|apikey)\s+)([^\s""',;}\]]+)",
        RegexOptions.CultureInvariant)]
    private static partial Regex AuthorizationHeaderRegex();

    [GeneratedRegex(
        @"(?i)(""(?:authorization|x-api-key|api-key|api_key|apikey|access_token|refresh_token|client_secret)""\s*:\s*"")([^""\\]*(?:\\.[^""\\]*)*)("")",
        RegexOptions.CultureInvariant)]
    private static partial Regex JsonAuthorizationRegex();

    [GeneratedRegex(
        @"(?i)\bBearer\s+[A-Za-z0-9._\-+/=]{8,}",
        RegexOptions.CultureInvariant)]
    private static partial Regex BearerTokenRegex();

    [GeneratedRegex(
        @"(?i)(""(?:apiKey|secret|token|password)""\s*:\s*"")([^""\\]*(?:\\.[^""\\]*)*)("")",
        RegexOptions.CultureInvariant)]
    private static partial Regex JsonApiKeyRegex();

    [GeneratedRegex(
        @"(?i)((?:x-api-key|api[-_]?key|access[-_]?token|client[-_]?secret)\s*[:=]\s*['""]?)([A-Za-z0-9._\-+/=]{6,})",
        RegexOptions.CultureInvariant)]
    private static partial Regex KeyValueSecretRegex();

    [GeneratedRegex(
        @"\b(?:sk-(?:proj-|live-|test-)?[A-Za-z0-9_\-]{12,}|gh[pous]_[A-Za-z0-9]{16,}|github_pat_[A-Za-z0-9_]{20,}|AIza[A-Za-z0-9_\-]{20,})\b",
        RegexOptions.CultureInvariant)]
    private static partial Regex KnownTokenPrefixRegex();

    [GeneratedRegex(
        @"\beyJ[A-Za-z0-9_\-]{10,}\.eyJ[A-Za-z0-9_\-]{10,}\.[A-Za-z0-9_\-]{10,}\b",
        RegexOptions.CultureInvariant)]
    private static partial Regex JwtTokenRegex();
}
