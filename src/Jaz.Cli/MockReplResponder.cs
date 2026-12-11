using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Jaz;

internal sealed class MockReplResponder
{
    private static readonly Regex NumberExpression = new(
        @"-?\d+(?:\.\d+)?(?:\s*(?:\+|\-|\*|/|%)\s*-?\d+(?:\.\d+)?)+",
        RegexOptions.CultureInvariant);

    private static readonly Regex ComparisonExpression = new(
        @"-?\d+(?:\.\d+)?\s*(?:==|!=|<=|>=|<|>)\s*-?\d+(?:\.\d+)?",
        RegexOptions.CultureInvariant);

    private static readonly Regex Number = new(
        @"-?\d+(?:\.\d+)?",
        RegexOptions.CultureInvariant);

    public ValueTask<LlmResponse> CompleteAsync(
        IReadOnlyList<JazMessage> messages,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        (string prompt, int occurrence) = GetPrompt(messages);
        string variable = "__jaz_mock_result_" + occurrence.ToString(CultureInfo.InvariantCulture);
        if (messages.LastOrDefault()?.Provenance == MessageProvenance.Observation)
        {
            string observation = messages[^1].Content ?? string.Empty;
            if (LooksLikeError(observation))
            {
                return new ValueTask<LlmResponse>(
                    Response("return " + CreateDefaultExpression(GetReturnType(messages)) + ";"));
            }

            return new ValueTask<LlmResponse>(Response("return " + variable + ";"));
        }

        string type = GetReturnType(messages);
        string expression = CreateExpression(prompt, type);
        return new ValueTask<LlmResponse>(
            Response($"var {variable} = {expression}; Console.WriteLine({variable});"));
    }

    public LlmResponse Complete(IReadOnlyList<JazMessage> messages) =>
        CompleteAsync(messages).AsTask().GetAwaiter().GetResult();

    private static LlmResponse Response(string code) =>
        new(code, 0, 0, 0, 0m);

    private static (string Prompt, int Occurrence) GetPrompt(IReadOnlyList<JazMessage> messages)
    {
        string prompt = string.Empty;
        int occurrence = 0;
        foreach (JazMessage message in messages)
        {
            if (message.Role != MessageRole.User ||
                string.IsNullOrEmpty(message.Content))
            {
                continue;
            }

            string? value = ExtractBlock(message.Content, "prompt");
            if (value is null)
            {
                continue;
            }

            prompt = value;
            occurrence++;
        }

        return (prompt, Math.Max(1, occurrence));
    }

    private static string GetReturnType(IReadOnlyList<JazMessage> messages)
    {
        for (int index = messages.Count - 1; index >= 0; index--)
        {
            string? content = messages[index].Content;
            if (content is null)
            {
                continue;
            }

            const string marker = "<return type=\"";
            int start = content.LastIndexOf(marker, StringComparison.Ordinal);
            if (start < 0)
            {
                continue;
            }

            start += marker.Length;
            int end = content.IndexOf('"', start);
            if (end > start)
            {
                return content[start..end];
            }
        }

        return "object";
    }

    private static string? ExtractBlock(string content, string name)
    {
        string open = "<" + name + " type=\"";
        int typeStart = content.IndexOf(open, StringComparison.Ordinal);
        if (typeStart < 0)
        {
            return null;
        }

        int valueStart = content.IndexOf(">\n", typeStart, StringComparison.Ordinal);
        if (valueStart < 0)
        {
            valueStart = content.IndexOf('>', typeStart);
        }

        if (valueStart < 0)
        {
            return null;
        }

        valueStart++;
        while (valueStart < content.Length &&
               content[valueStart] is '\r' or '\n')
        {
            valueStart++;
        }

        string close = "</" + name + ">";
        int valueEnd = content.IndexOf(close, valueStart, StringComparison.Ordinal);
        if (valueEnd < 0)
        {
            return null;
        }

        return content[valueStart..valueEnd].TrimEnd('\r', '\n');
    }

    private static string CreateExpression(string prompt, string type)
    {
        string normalizedType = type.ToLowerInvariant();
        return normalizedType switch
        {
            "int" or "int32" => IntegerExpression(prompt),
            "long" or "int64" => IntegerExpression(prompt) + "L",
            "double" => DecimalExpression(prompt, string.Empty),
            "decimal" => DecimalExpression(prompt, "m"),
            "bool" or "boolean" => BoolExpression(prompt),
            "ireadonlylist<object?>" or "list" or "list<object>" =>
                ListExpression(prompt),
            "ireadonlydictionary<string, object?>" or "dict" or "dictionary" =>
                DictionaryExpression(prompt),
            "jsonnode" or "json" => JsonExpression(prompt),
            "object" or "object?" => ObjectExpression(prompt),
            _ => StringExpression(prompt)
        };
    }

    private static string CreateDefaultExpression(string type) =>
        type.ToLowerInvariant() switch
        {
            "int" or "int32" => "0",
            "long" or "int64" => "0L",
            "double" => "0d",
            "decimal" => "0m",
            "bool" or "boolean" => "false",
            "ireadonlylist<object?>" or "list" or "list<object>" =>
                "new List<object>()",
            "ireadonlydictionary<string, object?>" or "dict" or "dictionary" =>
                "__jaz_mock_host_dictionary",
            "jsonnode" or "json" => "JsonNode.Parse(\"{}\")",
            "string" => "\"\"",
            _ => "null"
        };

    private static bool LooksLikeError(string observation)
    {
        string[] markers =
        [
            "Exception:",
            "CSharpSyntaxException",
            "not defined",
            "cannot",
            "invalid",
            "denied",
            "expected",
            "DivideByZero"
        ];
        return markers.Any(marker =>
            observation.Contains(marker, StringComparison.OrdinalIgnoreCase));
    }

    private static string IntegerExpression(string prompt)
    {
        Match expression = NumberExpression.Match(prompt);
        if (expression.Success && !expression.Value.Contains('.', StringComparison.Ordinal))
        {
            return expression.Value;
        }

        Match number = Number.Match(prompt);
        return number.Success
            ? number.Value.Split('.')[0]
            : "0";
    }

    private static string DecimalExpression(string prompt, string suffix)
    {
        Match expression = NumberExpression.Match(prompt);
        if (expression.Success)
        {
            return Number.Replace(
                expression.Value,
                match => match.Value + (suffix.Length == 0 ? "d" : suffix));
        }

        Match number = Number.Match(prompt);
        string effectiveSuffix = suffix.Length == 0 ? "d" : suffix;
        return number.Success
            ? number.Value + effectiveSuffix
            : "0" + effectiveSuffix;
    }

    private static string BoolExpression(string prompt)
    {
        Match comparison = ComparisonExpression.Match(prompt);
        if (comparison.Success)
        {
            return comparison.Value;
        }

        return prompt.Contains("not", StringComparison.OrdinalIgnoreCase) ||
               prompt.Contains("false", StringComparison.OrdinalIgnoreCase)
            ? "false"
            : "true";
    }

    private static string ListExpression(string prompt)
    {
        MatchCollection numbers = Number.Matches(prompt);
        StringBuilder values = new();
        int count = 0;
        foreach (Match match in numbers)
        {
            if (count++ > 0)
            {
                values.Append(", ");
            }

            values.Append(match.Value);
        }

        if (count == 0)
        {
            values.Append("0");
        }

        return $"new List<object> {{ {values} }}";
    }

    private static string DictionaryExpression(string prompt)
    {
        _ = prompt;
        return "__jaz_mock_host_dictionary";
    }

    private static string JsonExpression(string prompt)
    {
        Match number = Number.Match(prompt);
        string value = number.Success ? number.Value : Quote(prompt);
        string json = "{\"answer\":" + value + "}";
        return $"JsonNode.Parse({Quote(json)})";
    }

    private static string ObjectExpression(string prompt)
    {
        if (prompt.Contains("integer", StringComparison.OrdinalIgnoreCase) ||
            Regex.IsMatch(
                prompt,
                @"\bint\b",
                RegexOptions.IgnoreCase |
                RegexOptions.CultureInvariant))
        {
            return IntegerExpression(prompt);
        }

        if (prompt.Contains("list", StringComparison.OrdinalIgnoreCase))
        {
            return ListExpression(prompt);
        }

        if (prompt.Contains("json", StringComparison.OrdinalIgnoreCase))
        {
            return JsonExpression(prompt);
        }

        if (prompt.Contains("dict", StringComparison.OrdinalIgnoreCase) ||
            prompt.Contains("dictionary", StringComparison.OrdinalIgnoreCase))
        {
            return DictionaryExpressionForMock(prompt);
        }

        if (prompt.Contains("bool", StringComparison.OrdinalIgnoreCase) ||
            prompt.Contains("boolean", StringComparison.OrdinalIgnoreCase))
        {
            return BoolExpression(prompt);
        }

        Match comparison = ComparisonExpression.Match(prompt);
        if (comparison.Success)
        {
            return comparison.Value;
        }

        Match expression = NumberExpression.Match(prompt);
        if (expression.Success)
        {
            return expression.Value;
        }

        Match number = Number.Match(prompt);
        if (number.Success)
        {
            return number.Value;
        }

        if (prompt.Contains("true", StringComparison.OrdinalIgnoreCase) ||
            prompt.Contains("false", StringComparison.OrdinalIgnoreCase))
        {
            return BoolExpression(prompt);
        }

        return Quote("mock: " + prompt);
    }

    private static string DictionaryExpressionForMock(string prompt)
    {
        Match number = Number.Match(prompt);
        string value = number.Success ? number.Value : Quote(prompt);
        return $"new Dictionary<string, object> {{ {{ \"answer\", {value} }} }}";
    }

    private static string StringExpression(string prompt) =>
        Quote("mock: " + prompt);

    private static string Quote(string value)
    {
        StringBuilder text = new("\"");
        foreach (char character in value)
        {
            _ = character switch
            {
                '\\' => text.Append("\\\\"),
                '"' => text.Append("\\\""),
                '\r' => text.Append("\\r"),
                '\n' => text.Append("\\n"),
                '\t' => text.Append("\\t"),
                _ when char.IsControl(character) =>
                    text.Append("\\u").Append(((int)character).ToString("x4", CultureInfo.InvariantCulture)),
                _ => text.Append(character)
            };
        }

        return text.Append('"').ToString();
    }
}
