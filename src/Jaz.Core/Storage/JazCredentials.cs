using System.Collections.ObjectModel;
using System.Text.Json;

namespace Jaz;

public sealed class JazCredentials
{
    private readonly ReadOnlyDictionary<string, ReadOnlyDictionary<string, string>> _providers;

    public JazCredentials(IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>? providers = null)
    {
        Dictionary<string, ReadOnlyDictionary<string, string>> copy = new(StringComparer.OrdinalIgnoreCase);
        if (providers is not null)
        {
            foreach (KeyValuePair<string, IReadOnlyDictionary<string, string>> provider in providers)
            {
                copy[provider.Key] = new ReadOnlyDictionary<string, string>(
                    new Dictionary<string, string>(provider.Value, StringComparer.OrdinalIgnoreCase));
            }
        }

        _providers = new ReadOnlyDictionary<string, ReadOnlyDictionary<string, string>>(copy);
    }

    public static string DefaultPath => SecureJsonFile.ResolveHomeFile("credentials.json");

    public IReadOnlyDictionary<string, ReadOnlyDictionary<string, string>> Providers => _providers;

    public string? this[string provider, string name] => Get(provider, name);

    public string? Get(string provider, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return _providers.TryGetValue(provider, out ReadOnlyDictionary<string, string>? values) &&
               values.TryGetValue(name, out string? value)
            ? value
            : null;
    }

    public JazCredentials With(string provider, string name, string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(value);
        Dictionary<string, IReadOnlyDictionary<string, string>> providers = Copy();
        Dictionary<string, string> values = providers.TryGetValue(provider, out IReadOnlyDictionary<string, string>? current)
            ? new Dictionary<string, string>(current, StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        values[name] = value;
        providers[provider] = new ReadOnlyDictionary<string, string>(values);
        return new JazCredentials(providers);
    }

    public JazCredentials Without(string provider, string? name = null)
    {
        Dictionary<string, IReadOnlyDictionary<string, string>> providers = Copy();
        if (name is null)
        {
            providers.Remove(provider);
            return new JazCredentials(providers);
        }

        if (!providers.TryGetValue(provider, out IReadOnlyDictionary<string, string>? current))
        {
            return this;
        }

        Dictionary<string, string> values = new(current, StringComparer.OrdinalIgnoreCase);
        values.Remove(name);
        if (values.Count == 0)
        {
            providers.Remove(provider);
        }
        else
        {
            providers[provider] = values;
        }

        return new JazCredentials(providers);
    }

    public static JazCredentials Load(string? path = null)
    {
        path ??= DefaultPath;
        byte[] bytes = SecureJsonFile.Read(path);
        if (bytes.Length == 0)
        {
            return new JazCredentials();
        }

        try
        {
            Dictionary<string, Dictionary<string, string>>? document =
                JsonSerializer.Deserialize(bytes, CoreJsonContext.Default.CredentialsDocument);
            if (document is null)
            {
                throw new JsonException("The credentials document is not an object.");
            }

            Dictionary<string, IReadOnlyDictionary<string, string>> providers = new(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, Dictionary<string, string>> provider in document)
            {
                providers[provider.Key] = provider.Value;
            }

            return new JazCredentials(providers);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            throw new JazStorageException(path, "The JAZ credentials file is malformed.");
        }
    }

    public static string? Resolve(string provider, string name, string? path = null) =>
        Load(path).Get(provider, name);

    public void Save(string? path = null)
    {
        path ??= DefaultPath;
        Dictionary<string, Dictionary<string, string>> document = new(StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<string, ReadOnlyDictionary<string, string>> provider in _providers)
        {
            document[provider.Key] = new Dictionary<string, string>(provider.Value, StringComparer.OrdinalIgnoreCase);
        }

        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(
            document,
            CoreJsonContext.Default.CredentialsDocument);
        SecureJsonFile.WriteAtomic(path, bytes, ownerOnly: true);
    }

    public override string ToString() => "<JazCredentials: redacted>";

    private Dictionary<string, IReadOnlyDictionary<string, string>> Copy()
    {
        Dictionary<string, IReadOnlyDictionary<string, string>> result = new(StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<string, ReadOnlyDictionary<string, string>> provider in _providers)
        {
            result[provider.Key] = provider.Value;
        }

        return result;
    }
}
