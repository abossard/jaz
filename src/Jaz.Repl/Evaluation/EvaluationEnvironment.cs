using Jaz.Repl.Ast;

namespace Jaz;

internal sealed class EvaluationEnvironment
{
    private readonly EvaluationEnvironment? _parent;
    private readonly Dictionary<string, VariableCell> _cells = new(StringComparer.Ordinal);

    public EvaluationEnvironment(EvaluationEnvironment? parent = null) => _parent = parent;

    public bool ContainsLocal(string name) => _cells.ContainsKey(name);

    public bool Contains(string name) =>
        _cells.ContainsKey(name) || (_parent?.Contains(name) ?? false);

    public void Declare(
        string name,
        object? value,
        ReplTypeSyntax? type = null,
        bool protectedBinding = false)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("A variable name is required.", nameof(name));
        }

        if (!_cells.TryAdd(
                name,
                new VariableCell(value, type, protectedBinding)))
        {
            throw new InvalidOperationException($"The name '{name}' is already declared in this scope.");
        }
    }

    public void DeclareOrReplace(
        string name,
        object? value,
        ReplTypeSyntax? type = null)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("A variable name is required.", nameof(name));
        }

        if (_cells.TryGetValue(name, out VariableCell? existing) &&
            existing.IsProtected)
        {
            throw new ReplInputConflictException(
                $"Cannot declare protected input '{name}'.");
        }

        _cells[name] = new VariableCell(value, type, isProtected: false);
    }

    public bool TryDeclare(
        string name,
        object? value,
        ReplTypeSyntax? type = null,
        bool protectedBinding = false) =>
        _cells.TryAdd(name, new VariableCell(value, type, protectedBinding));

    public object? Get(string name)
    {
        if (!TryGet(name, out object? value))
        {
            throw new InvalidOperationException($"The name '{name}' is not defined.");
        }

        return value;
    }

    public bool TryGet(string name, out object? value)
    {
        if (_cells.TryGetValue(name, out VariableCell? cell))
        {
            value = cell.Value;
            return true;
        }

        if (_parent is not null)
        {
            return _parent.TryGet(name, out value);
        }

        value = null;
        return false;
    }

    public VariableCell GetCell(string name)
    {
        if (_cells.TryGetValue(name, out VariableCell? cell))
        {
            return cell;
        }

        return _parent?.GetCell(name)
            ?? throw new InvalidOperationException($"The name '{name}' is not defined.");
    }

    public bool TryGetLocal(string name, out VariableCell? cell) =>
        _cells.TryGetValue(name, out cell);

    public IEnumerable<string> ProtectedNames =>
        _cells
            .Where(static pair => pair.Value.IsProtected)
            .Select(static pair => pair.Key);

    public void Remove(string name, bool allowMissing)
    {
        if (_cells.Remove(name))
        {
            return;
        }

        if (!allowMissing)
        {
            throw new MissingDropTargetException($"The namespace has no binding named '{name}'.");
        }
    }

    public Dictionary<string, object?> SnapshotValues()
    {
        Dictionary<string, object?> result = new(StringComparer.Ordinal);
        if (_parent is not null)
        {
            foreach (KeyValuePair<string, object?> pair in _parent.SnapshotValues())
            {
                result[pair.Key] = pair.Value;
            }
        }

        foreach (KeyValuePair<string, VariableCell> pair in _cells)
        {
            result[pair.Key] = pair.Value.Value;
        }

        return result;
    }
}

internal sealed class VariableCell
{
    public VariableCell(object? value, ReplTypeSyntax? type, bool isProtected)
    {
        Value = value;
        Type = type;
        IsProtected = isProtected;
    }

    public object? Value { get; set; }

    public ReplTypeSyntax? Type { get; set; }

    public bool IsProtected { get; }
}
