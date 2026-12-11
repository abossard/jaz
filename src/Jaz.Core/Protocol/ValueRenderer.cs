using System.Collections;
using System.Globalization;
using System.Text.Json.Nodes;

namespace Jaz;

public static class ValueRenderer
{
    public static JazValue Render(string name, object? value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        try
        {
            return new JazValue(name, TypeName(value), RenderText(value));
        }
        catch (Exception exception) when (exception is not InputRenderException)
        {
            throw new InputRenderException($"The input '{name}' could not be rendered.", exception);
        }
    }

    private const int MaxRenderDepth = 32;

    public static string RenderText(object? value) =>
        RenderTextCore(value, new HashSet<object>(ReferenceEqualityComparer.Instance), 0);

    private static string RenderTextCore(object? value, HashSet<object> visited, int depth)
    {
        if (depth >= MaxRenderDepth)
        {
            return "[...]";
        }

        return value switch
        {
            null => "null",
            IJazDescribable describable => describable.Describe() ?? string.Empty,
            string text => text,
            char character => character.ToString(),
            bool boolean => boolean ? "true" : "false",
            byte or sbyte or short or ushort or int or uint or long or ulong
                => Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty,
            float number => number.ToString("R", CultureInfo.InvariantCulture),
            double number => number.ToString("R", CultureInfo.InvariantCulture),
            decimal number => number.ToString(CultureInfo.InvariantCulture),
            DateTime time => time.ToString("O", CultureInfo.InvariantCulture),
            DateTimeOffset time => time.ToString("O", CultureInfo.InvariantCulture),
            Guid guid => guid.ToString("D"),
            JsonNode node => node.ToJsonString(),
            IReadOnlyDictionary<string, object?> dictionary => RenderObjectDictionary(dictionary, visited, depth),
            IDictionary dictionary => RenderDictionary(dictionary, visited, depth),
            IEnumerable enumerable => RenderSequence(enumerable, visited, depth),
            _ => value.ToString() ?? string.Empty
        };
    }

    public static string TypeName(object? value) => value switch
    {
        null => "null",
        JazTool => "JazTool",
        JazToolGroup => "JazToolGroup",
        string => "string",
        bool => "bool",
        int => "int",
        long => "long",
        double => "double",
        decimal => "decimal",
        JsonNode => "JsonNode",
        IReadOnlyDictionary<string, object?> => "IReadOnlyDictionary<string, object?>",
        IDictionary => "IDictionary",
        IEnumerable => "IEnumerable",
        _ => value.GetType().Name
    };

    private static string RenderSequence(IEnumerable values, HashSet<object> visited, int depth)
    {
        if (!visited.Add(values))
        {
            return "[...]";
        }

        try
        {
            List<string> items = [];
            foreach (object? value in values)
            {
                items.Add(RenderTextCore(value, visited, depth + 1));
                if (items.Count == 256)
                {
                    items.Add("[...additional items omitted...]");
                    break;
                }
            }

            return "[" + string.Join(", ", items) + "]";
        }
        finally
        {
            visited.Remove(values);
        }
    }

    private static string RenderDictionary(IDictionary values, HashSet<object> visited, int depth)
    {
        if (!visited.Add(values))
        {
            return "{...}";
        }

        try
        {
            List<string> items = [];
            foreach (DictionaryEntry entry in values)
            {
                items.Add($"{RenderTextCore(entry.Key, visited, depth + 1)}: {RenderTextCore(entry.Value, visited, depth + 1)}");
                if (items.Count == 256)
                {
                    items.Add("[...additional entries omitted...]");
                    break;
                }
            }

            return "{ " + string.Join(", ", items) + " }";
        }
        finally
        {
            visited.Remove(values);
        }
    }

    private static string RenderObjectDictionary(IReadOnlyDictionary<string, object?> values, HashSet<object> visited, int depth)
    {
        if (!visited.Add(values))
        {
            return "{...}";
        }

        try
        {
            List<string> items = [];
            foreach (KeyValuePair<string, object?> entry in values)
            {
                items.Add($"{RenderTextCore(entry.Key, visited, depth + 1)}: {RenderTextCore(entry.Value, visited, depth + 1)}");
                if (items.Count == 256)
                {
                    items.Add("[...additional entries omitted...]");
                    break;
                }
            }

            return "{ " + string.Join(", ", items) + " }";
        }
        finally
        {
            visited.Remove(values);
        }
    }
}
