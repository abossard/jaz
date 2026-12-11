using System.Collections.ObjectModel;

namespace Jaz;

public sealed class JazToolGroup : IJazDescribable
{
    private readonly ReadOnlyDictionary<string, JazTool> _tools;

    public JazToolGroup(string name, IReadOnlyList<JazTool> tools)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(tools);

        Dictionary<string, JazTool> copy = new(StringComparer.Ordinal);
        foreach (JazTool tool in tools)
        {
            if (!copy.TryAdd(tool.Name, tool))
            {
                throw new ArgumentException($"Tool group '{name}' contains duplicate tool name '{tool.Name}'.", nameof(tools));
            }
        }

        Name = name;
        _tools = new ReadOnlyDictionary<string, JazTool>(copy);
    }

    public string Name { get; }

    public IReadOnlyDictionary<string, JazTool> Tools => _tools;

    public JazTool this[string name] => _tools.TryGetValue(name, out JazTool? tool)
        ? tool
        : throw new KeyNotFoundException($"Tool group '{Name}' has no tool '{name}'.");

    public ValueTask<object?> InvokeAsync(
        string toolName,
        IReadOnlyDictionary<string, object?>? arguments = null,
        CancellationToken cancellationToken = default) =>
        this[toolName].InvokeAsync(new JazToolCall(toolName, arguments), cancellationToken);

    public string Describe()
    {
        if (_tools.Count == 0)
        {
            return $"Tool group '{Name}' contains no tools.";
        }

        return string.Join(Environment.NewLine + Environment.NewLine, _tools.Select(pair => pair.Value.Describe()));
    }
}
