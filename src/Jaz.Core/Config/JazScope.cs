using System.Collections.ObjectModel;

namespace Jaz;

public static class JazScope
{
    private static readonly AsyncLocal<ReadOnlyDictionary<string, object?>?> Values = new();

    public static IDisposable Enter(IReadOnlyDictionary<string, object?> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        ValidateNames(values.Keys);

        Dictionary<string, object?> merged = Values.Value is null
            ? new Dictionary<string, object?>(StringComparer.Ordinal)
            : new Dictionary<string, object?>(Values.Value, StringComparer.Ordinal);
        foreach (KeyValuePair<string, object?> pair in values)
        {
            merged[pair.Key] = pair.Value;
        }

        ReadOnlyDictionary<string, object?>? prior = Values.Value;
        Values.Value = new ReadOnlyDictionary<string, object?>(merged);
        return new Scope(prior);
    }

    internal static IDisposable EnterInherited(IReadOnlyDictionary<string, object?> inherited)
    {
        ArgumentNullException.ThrowIfNull(inherited);
        Dictionary<string, object?> merged = new(inherited, StringComparer.Ordinal);
        if (Values.Value is not null)
        {
            foreach (KeyValuePair<string, object?> pair in Values.Value)
            {
                merged[pair.Key] = pair.Value;
            }
        }

        ReadOnlyDictionary<string, object?>? prior = Values.Value;
        Values.Value = new ReadOnlyDictionary<string, object?>(merged);
        return new Scope(prior);
    }

    public static IDisposable Enter(params KeyValuePair<string, object?>[] values)
    {
        Dictionary<string, object?> copy = new(StringComparer.Ordinal);
        foreach (KeyValuePair<string, object?> pair in values ?? throw new ArgumentNullException(nameof(values)))
        {
            if (!copy.TryAdd(pair.Key, pair.Value))
            {
                throw new ArgumentException($"Scope name '{pair.Key}' is repeated.", nameof(values));
            }
        }

        return Enter(copy);
    }

    internal static IReadOnlyDictionary<string, object?> Snapshot() =>
        Values.Value is null
            ? ReadOnlyDictionary<string, object?>.Empty
            : Values.Value;

    internal static void ValidateNames(IEnumerable<string> names)
    {
        foreach (string name in names)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            if (name == "__builtins__")
            {
                throw new KeyEditDeniedException("The name '__builtins__' is reserved by the REPL sandbox.");
            }
        }
    }

    private sealed class Scope(ReadOnlyDictionary<string, object?>? prior) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                Values.Value = prior;
            }
        }
    }
}
