namespace Jaz;

public readonly record struct Unset
{
    public static Unset Value => default;
}

public readonly record struct Optional<T>
{
    private readonly T? _value;

    private Optional(T value)
    {
        _value = value;
        IsSet = true;
    }

    public bool IsSet { get; }

    public T Value => IsSet
        ? _value!
        : throw new InvalidOperationException("The optional value is unset.");

    public static Optional<T> Of(T value) => new(value);

    public bool TryGetValue(out T value)
    {
        if (IsSet)
        {
            value = _value!;
            return true;
        }

        value = default!;
        return false;
    }

    public static implicit operator Optional<T>(T value) => Of(value);

    public static implicit operator Optional<T>(Unset _) => default;
}
