using System.Text.Json;

namespace Jaz;

[System.Text.Json.Serialization.JsonUnmappedMemberHandling(
    System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public sealed record JazSettings
{
    public JazSettings(
        string backend = "copilot",
        string? model = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(backend);
        Backend = backend;
        Model = model;
    }

    public string Backend { get; init; }

    public string? Model { get; init; }

    public static string DefaultPath => SecureJsonFile.ResolveHomeFile("settings.json");

    public static JazSettings Load(string? path = null)
    {
        path ??= DefaultPath;
        byte[] bytes = SecureJsonFile.Read(path);
        if (bytes.Length == 0)
        {
            return new JazSettings();
        }

        if (SecureJsonFile.HasSecretProperty(bytes))
        {
            throw new JazStorageException(
                path,
                "The JAZ settings file cannot contain API keys, secrets, or provider endpoints.");
        }

        try
        {
            return JsonSerializer.Deserialize(bytes, CoreJsonContext.Default.JazSettings)
                ?? throw new JsonException("The settings document is null.");
        }
        catch (JsonException)
        {
            throw new JazStorageException(path, "The JAZ settings file is malformed.");
        }
    }

    public void Save(string? path = null)
    {
        path ??= DefaultPath;
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(this, CoreJsonContext.Default.JazSettings);
        SecureJsonFile.WriteAtomic(path, bytes, ownerOnly: true);
    }
}
