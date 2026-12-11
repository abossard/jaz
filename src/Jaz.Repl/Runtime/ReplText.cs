using System.Globalization;
using System.Text.Json.Nodes;

namespace Jaz;

internal static class ReplText
{
    public static string Of(object? value) => value switch
    {
        null => string.Empty,
        string text => text,
        System.Collections.IEnumerable or JsonNode => ValueRenderer.RenderText(value),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty
    };
}
