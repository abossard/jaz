namespace Jaz;

public delegate bool JazParameterParser(object? input, out object? value, out string? error);

public sealed record JazParameter
{
    public JazParameter(
        string name,
        string description,
        bool isRequired = true,
        JazParameterParser? parser = null,
        object? defaultValue = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        Name = name;
        Description = description;
        IsRequired = isRequired;
        Parser = parser;
        DefaultValue = defaultValue;
    }

    public string Name { get; init; }

    public string Description { get; init; }

    public bool IsRequired { get; init; }

    public JazParameterParser? Parser { get; init; }

    public object? DefaultValue { get; init; }
}
