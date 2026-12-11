namespace Jaz;

internal static class CodeFence
{
    private static readonly string[] CSharpTags = ["csharp", "cs", "c#", "dotnet"];

    public static string Unwrap(string text)
    {
        string[] lines = text.Split('\n');
        int open = FindOpening(lines);
        if (open < 0)
        {
            return text;
        }

        (char marker, int length, _) = ParseFence(lines[open])!.Value;
        int close = -1;
        for (int index = lines.Length - 1; index > open; index--)
        {
            if (IsClosing(lines[index], marker, length))
            {
                close = index;
                break;
            }
        }

        int end = close < 0 ? lines.Length : close;
        return string.Join('\n', lines[(open + 1)..end]).Trim('\r', '\n');
    }

    private static int FindOpening(string[] lines)
    {
        for (int index = 0; index < lines.Length; index++)
        {
            if (string.IsNullOrWhiteSpace(lines[index]))
            {
                continue;
            }

            if (ParseFence(lines[index]) is not null)
            {
                return index;
            }

            break;
        }

        for (int index = 0; index < lines.Length; index++)
        {
            if (ParseFence(lines[index]) is (_, _, string tag) &&
                CSharpTags.Contains(tag, StringComparer.OrdinalIgnoreCase))
            {
                return index;
            }
        }

        return -1;
    }

    private static (char Marker, int Length, string Tag)? ParseFence(string line)
    {
        string trimmed = line.Trim();
        if (trimmed.Length < 3 || trimmed[0] is not ('`' or '~'))
        {
            return null;
        }

        char marker = trimmed[0];
        int length = 0;
        while (length < trimmed.Length && trimmed[length] == marker)
        {
            length++;
        }

        if (length < 3)
        {
            return null;
        }

        string tag = trimmed[length..].Trim();
        return marker == '`' && tag.Contains('`', StringComparison.Ordinal)
            ? null
            : (marker, length, tag);
    }

    private static bool IsClosing(string line, char marker, int length)
    {
        string trimmed = line.Trim();
        return trimmed.Length >= length && trimmed.All(character => character == marker);
    }
}
