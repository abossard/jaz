using System.Text;
using System.Text.Json;

namespace Jaz;

internal sealed class FoundrySafeBody
{
    private FoundrySafeBody(byte[] textBytes, string? text, JsonElement? element)
    {
        TextBytes = textBytes;
        Text = text;
        Element = element;
    }

    internal byte[] TextBytes { get; }

    internal string? Text { get; }

    internal JsonElement? Element { get; }

    internal static FoundrySafeBody Create(byte[] body, FoundryAuthContext auth)
    {
        if (body.Length == 0)
        {
            return new FoundrySafeBody([], text: null, element: null);
        }

        string text = auth.Redact(Encoding.UTF8.GetString(body)).TrimStart('\uFEFF');
        if (text.Length == 0)
        {
            return new FoundrySafeBody([], text: null, element: null);
        }

        byte[] textBytes = Encoding.UTF8.GetBytes(text);
        JsonElement? element = null;
        try
        {
            element = JsonSerializer.Deserialize(
                textBytes,
                FoundryJsonContext.Default.JsonElement);
        }
        catch (JsonException)
        {
        }

        return new FoundrySafeBody(textBytes, text, element);
    }
}
