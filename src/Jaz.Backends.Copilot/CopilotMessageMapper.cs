namespace Jaz;

internal sealed record CopilotTurn(MessageRole Role, string Content);

internal sealed record CopilotConversation(
    string SystemText,
    IReadOnlyList<CopilotTurn> Turns,
    string Prompt,
    bool Flattened);

internal static class CopilotMessageMapper
{
    private static readonly string[] RoleMarkers =
    [
        "[[user]]",
        "[[assistant]]",
        "[[system]]",
        "[[developer]]",
        "[[tool]]"
    ];

    public static CopilotConversation Map(IReadOnlyList<JazMessage> messages)
    {
        List<string> systemParts = [];
        List<CopilotTurn> turns = [];

        foreach (JazMessage message in messages)
        {
            string content = message.Content ?? string.Empty;
            if (message.Role is MessageRole.System or MessageRole.Developer)
            {
                if (content.Length > 0)
                {
                    systemParts.Add(content);
                }
            }
            else
            {
                turns.Add(new CopilotTurn(message.Role, content));
            }
        }

        (string prompt, bool flattened) = Render(turns);
        return new CopilotConversation(
            string.Join("\n\n", systemParts),
            turns,
            prompt,
            flattened);
    }

    public static (string Prompt, bool Flattened) Render(IReadOnlyList<CopilotTurn> turns)
    {
        if (turns.Count == 1 && turns[0].Role == MessageRole.User)
        {
            return (turns[0].Content, false);
        }

        return (
            string.Join(
                "\n\n",
                turns.Select(static turn => $"[[{RoleName(turn.Role)}]]\n{turn.Content}")),
            true);
    }

    public static (string? Content, int TrimmedCharacters) Trim(
        string? content,
        bool roleMarkers,
        bool sessionMarkers)
    {
        if (string.IsNullOrEmpty(content))
        {
            return (content, 0);
        }

        int lineStart = 0;
        while (lineStart <= content.Length)
        {
            int newline = content.IndexOf('\n', lineStart);
            int lineEnd = newline < 0 ? content.Length : newline;
            ReadOnlySpan<char> line = content.AsSpan(lineStart, lineEnd - lineStart);
            line = TrimLineEnd(line);

            bool isLeak = (roleMarkers && IsRoleMarker(line))
                || (sessionMarkers && IsSessionMarker(line));
            if (isLeak)
            {
                string trimmed = content[..lineStart].TrimEnd();
                return (trimmed, content.Length - trimmed.Length);
            }

            if (newline < 0)
            {
                break;
            }

            lineStart = newline + 1;
        }

        return (content, 0);
    }

    private static string RoleName(MessageRole role) =>
        role switch
        {
            MessageRole.System => "system",
            MessageRole.User => "user",
            MessageRole.Assistant => "assistant",
            MessageRole.Developer => "developer",
            MessageRole.Tool => "tool",
            _ => "user"
        };

    private static ReadOnlySpan<char> TrimLineEnd(ReadOnlySpan<char> line)
    {
        int end = line.Length;
        while (end > 0 && line[end - 1] is '\r' or ' ' or '\t')
        {
            end--;
        }

        return line[..end];
    }

    private static bool IsRoleMarker(ReadOnlySpan<char> line)
    {
        foreach (string marker in RoleMarkers)
        {
            if (line.SequenceEqual(marker))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsSessionMarker(ReadOnlySpan<char> line) =>
        line.StartsWith("<current_datetime>", StringComparison.Ordinal)
        || line.StartsWith("user<current_datetime>", StringComparison.Ordinal)
        || line.StartsWith("assistant<current_datetime>", StringComparison.Ordinal)
        || IsExitMarker(line)
        || IsTimingMarker(line);

    private static bool IsExitMarker(ReadOnlySpan<char> line)
    {
        const string prefix = "[exit=";
        const string suffix = "]";
        if (!line.StartsWith(prefix, StringComparison.Ordinal)
            || !line.EndsWith(suffix, StringComparison.Ordinal)
            || line.Length <= prefix.Length + suffix.Length)
        {
            return false;
        }

        ReadOnlySpan<char> value = line[prefix.Length..^suffix.Length];
        if (!value.IsEmpty && value[0] == '+')
        {
            return false;
        }

        return int.TryParse(
            value,
            System.Globalization.NumberStyles.AllowLeadingSign,
            System.Globalization.CultureInfo.InvariantCulture,
            out _);
    }

    private static bool IsTimingMarker(ReadOnlySpan<char> line)
    {
        const string prefix = "*(";
        const string suffix = "s)*";
        if (!line.StartsWith(prefix, StringComparison.Ordinal)
            || !line.EndsWith(suffix, StringComparison.Ordinal)
            || line.Length <= prefix.Length + suffix.Length)
        {
            return false;
        }

        ReadOnlySpan<char> value = line[prefix.Length..^suffix.Length];
        int decimalPoint = value.IndexOf('.');
        if (decimalPoint <= 0 || decimalPoint == value.Length - 1)
        {
            return false;
        }

        return value[..decimalPoint].IndexOfAnyExceptInRange('0', '9') < 0
            && value[(decimalPoint + 1)..].IndexOfAnyExceptInRange('0', '9') < 0;
    }
}
