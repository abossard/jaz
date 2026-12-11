namespace Jaz;

internal enum CliInputKind
{
    Empty,
    CSharp,
    Agent,
    TypedCapture,
    Capture,
    Inspect,
    Command,
    Toggle,
    Invalid,
}

internal sealed record ParsedInput(
    CliInputKind Kind,
    string Content = "",
    string? Target = null,
    string? TypeName = null)
{
    public bool IsCapture => Kind is CliInputKind.Capture or CliInputKind.TypedCapture;
}

internal static class InputParser
{
    public static ParsedInput ParseInteractive(
        string? input,
        bool csharpMode = false) =>
        Parse(input, scriptMode: false, csharpMode);

    public static ParsedInput ParseScript(string? input) =>
        Parse(input, scriptMode: true);

    public static ParsedInput Parse(string? input, bool scriptMode, bool csharpMode = false)
    {
        string line = input ?? string.Empty;
        if (string.IsNullOrWhiteSpace(line))
        {
            return new ParsedInput(CliInputKind.Empty);
        }

        string trimmedStart = line.TrimStart();
        if (trimmedStart.StartsWith("/", StringComparison.Ordinal))
        {
            return new ParsedInput(CliInputKind.Command, trimmedStart);
        }

        if (trimmedStart.StartsWith("?", StringComparison.Ordinal))
        {
            string expression = trimmedStart[1..].Trim();
            return string.IsNullOrWhiteSpace(expression)
                ? new ParsedInput(CliInputKind.Empty)
                : new ParsedInput(CliInputKind.Inspect, expression);
        }

        if (trimmedStart.StartsWith("%", StringComparison.Ordinal))
        {
            return new ParsedInput(
                CliInputKind.Agent,
                trimmedStart[1..].TrimStart());
        }

        if (!scriptMode && trimmedStart.StartsWith("!", StringComparison.Ordinal))
        {
            return new ParsedInput(CliInputKind.Toggle, trimmedStart[1..].Trim());
        }

        ParsedInput? capture = ParseCapture(trimmedStart);
        if (capture is not null)
        {
            return capture;
        }

        if (trimmedStart.Contains("<-", StringComparison.Ordinal))
        {
            return new ParsedInput(
                CliInputKind.Invalid,
                "Invalid capture. Use x <- prompt or x: int <- prompt.");
        }

        return new ParsedInput(
            scriptMode || csharpMode ? CliInputKind.CSharp : CliInputKind.Agent,
            line);
    }

    private static ParsedInput? ParseCapture(string text)
    {
        int arrow = text.IndexOf("<-", StringComparison.Ordinal);
        if (arrow < 0)
        {
            return null;
        }

        string left = text[..arrow].Trim();
        string prompt = text[(arrow + 2)..].Trim();
        if (left.Length == 0 || prompt.Length == 0)
        {
            return null;
        }

        int colon = left.IndexOf(':');
        if (colon > 0)
        {
            string target = left[..colon].Trim();
            string type = left[(colon + 1)..].Trim().ToLowerInvariant();
            if (!IsIdentifier(target) || !IsTypeName(type))
            {
                return null;
            }

            return new ParsedInput(CliInputKind.TypedCapture, prompt, target, type);
        }

        string[] declaration = left.Split(
            (char[]?)null,
            StringSplitOptions.RemoveEmptyEntries |
            StringSplitOptions.TrimEntries);
        if (declaration.Length == 2 &&
            IsIdentifier(declaration[1]))
        {
            return new ParsedInput(
                CliInputKind.TypedCapture,
                prompt,
                declaration[1],
                declaration[0].ToLowerInvariant());
        }

        return IsIdentifier(left)
            ? new ParsedInput(CliInputKind.Capture, prompt, left)
            : null;
    }

    private static bool IsIdentifier(string value)
    {
        if (value.Length == 0 || !(char.IsLetter(value[0]) || value[0] == '_'))
        {
            return false;
        }

        return value.Skip(1).All(static character =>
            char.IsLetterOrDigit(character) || character == '_');
    }

    private static bool IsTypeName(string value) =>
        value.All(static character =>
            char.IsLetterOrDigit(character) ||
            character is '_' or '<' or '>' or '?' or ',' or ' ');
}
