namespace Jaz;

public sealed class JazTool : IJazDescribable
{
    private readonly Func<JazToolCall, CancellationToken, ValueTask<object?>> _handler;

    public JazTool(
        string name,
        string description,
        IReadOnlyList<JazParameter> parameters,
        Func<JazToolCall, CancellationToken, ValueTask<object?>> handler)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        ArgumentNullException.ThrowIfNull(handler);

        Name = name;
        Description = description;
        Parameters = Array.AsReadOnly((parameters ?? throw new ArgumentNullException(nameof(parameters))).ToArray());
        if (Parameters.Select(static parameter => parameter.Name).Distinct(StringComparer.Ordinal).Count() != Parameters.Count)
        {
            throw new ArgumentException("Tool parameter names must be unique.", nameof(parameters));
        }

        _handler = handler;
    }

    public JazTool(
        string name,
        string description,
        Func<JazToolCall, CancellationToken, ValueTask<object?>> handler)
        : this(name, description, Array.Empty<JazParameter>(), handler)
    {
    }

    public string Name { get; }

    public string Description { get; }

    public IReadOnlyList<JazParameter> Parameters { get; }

    public string Describe()
    {
        if (Parameters.Count == 0)
        {
            return $"{Description}\nSignature: {Name}()";
        }

        string signature = string.Join(", ", Parameters.Select(static parameter =>
            parameter.IsRequired ? parameter.Name : $"{parameter.Name} = {parameter.DefaultValue ?? "null"}"));
        string parameterText = string.Join(Environment.NewLine, Parameters.Select(static parameter =>
            $"- `{parameter.Name}`: {parameter.Description}{(parameter.IsRequired ? string.Empty : " (optional)")}"));
        return $"{Description}\nSignature: {Name}({signature})\n{parameterText}";
    }

    public async ValueTask<object?> InvokeAsync(
        JazToolCall call,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(call);

        if (!string.Equals(call.ToolName, Name, StringComparison.Ordinal))
        {
            throw new ArgumentException($"The call names '{call.ToolName}', but this tool is '{Name}'.", nameof(call));
        }

        Dictionary<string, object?> converted = new(call.Arguments, StringComparer.Ordinal);
        HashSet<string> known = Parameters.Select(static parameter => parameter.Name).ToHashSet(StringComparer.Ordinal);
        string? unknown = converted.Keys.FirstOrDefault(name => !known.Contains(name));
        if (unknown is not null)
        {
            throw new ArgumentException($"Tool '{Name}' has no parameter '{unknown}'.", nameof(call));
        }

        foreach (JazParameter parameter in Parameters)
        {
            if (!converted.TryGetValue(parameter.Name, out object? input))
            {
                if (parameter.IsRequired)
                {
                    throw new ArgumentException($"Tool '{Name}' requires parameter '{parameter.Name}'.", nameof(call));
                }

                converted[parameter.Name] = parameter.DefaultValue;
                continue;
            }

            object? parsed = null;
            if (parameter.Parser is not null &&
                !parameter.Parser(input, out parsed, out string? error))
            {
                throw new ArgumentException(error ?? $"Parameter '{parameter.Name}' is invalid.", nameof(call));
            }

            if (parameter.Parser is not null)
            {
                converted[parameter.Name] = parsed;
            }
        }

        return await _handler(new JazToolCall(Name, converted), cancellationToken).ConfigureAwait(false);
    }
}
