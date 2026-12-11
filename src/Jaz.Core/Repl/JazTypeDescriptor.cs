using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json.Nodes;

namespace Jaz;

public abstract class JazTypeDescriptor
{
    protected JazTypeDescriptor(string name, string? description = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name;
        Description = description ?? $"A {name} value.";
    }

    public string Name { get; }

    public string Description { get; }

    public abstract bool IsInstance(object? value);

    public abstract object? Coerce(object? value);

    public virtual string ContractDescription => $"<return type=\"{Name}\">{Description}</return>";
}

public sealed class JazTypeDescriptor<T> : JazTypeDescriptor
{
    private readonly Func<object?, bool> _isInstance;
    private readonly Func<object?, T> _coerce;

    public JazTypeDescriptor(
        string name,
        string? description = null,
        Func<object?, bool>? isInstance = null,
        Func<object?, T>? coerce = null)
        : base(name, description)
    {
        _isInstance = isInstance ?? IsT;
        _coerce = coerce ?? CoerceT;
    }

    public override bool IsInstance(object? value) => _isInstance(value);

    public override object? Coerce(object? value) => Convert(value);

    public T Convert(object? value)
    {
        if (_isInstance(value))
        {
            return (T)value!;
        }

        return _coerce(value);
    }

    public T Require(object? value, string? message = null)
    {
        if (!IsInstance(value))
        {
            throw new ReturnTypeException(message ?? $"Expected a {Name} return value.");
        }

        return (T)value!;
    }

    private static bool IsT(object? value) => value is T;

    private static T CoerceT(object? value)
    {
        if (value is T converted)
        {
            return converted;
        }

        throw new ReturnTypeException($"The returned value cannot be converted to {typeof(T).Name}.");
    }
}
