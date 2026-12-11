using System.Collections.ObjectModel;

namespace Jaz;

public sealed class CSharpReplState
{
    internal CSharpReplState(
        ReplInitialization initialization,
        RuntimeCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(initialization);
        ArgumentNullException.ThrowIfNull(catalog);

        SessionId = initialization.SessionId;
        ExecutionMode = initialization.ExecutionMode;
        Root = new EvaluationEnvironment();
        Catalog = catalog;
        _history = [];

        foreach (KeyValuePair<string, object?> entry in initialization.Scope)
        {
            Root.Declare(entry.Key, entry.Value);
        }

        foreach (KeyValuePair<string, object?> entry in initialization.Inputs)
        {
            Root.Declare(entry.Key, entry.Value, protectedBinding: true);
        }

        if (initialization.Subinvoke is not null)
        {
            Root.Declare(initialization.Subinvoke.Name, initialization.Subinvoke);
        }

        Root.Declare("gather", GatherFunction.Instance);
        Root.Declare("__history__", new ReadOnlyCollection<ReplHistoryEntry>(_history));
        Root.Declare("_", null);
        if (!initialization.ReplHistoryWithheld)
        {
            HistoryVisible = true;
        }
        else
        {
            Root.Remove("__history__", allowMissing: true);
        }
    }

    public string SessionId { get; }

    public ReplExecutionMode ExecutionMode { get; }

    internal EvaluationEnvironment Root { get; }

    internal RuntimeCatalog Catalog { get; }

    internal IReadOnlyList<ReplHistoryEntry> History => _history;

    internal bool HistoryVisible { get; }

    internal IEnumerable<string> ProtectedNames => Root.ProtectedNames;

    private readonly List<ReplHistoryEntry> _history;

    internal void AddHistory(ReplHistoryEntry entry) => _history.Add(entry);

    internal void ClearHistory() => _history.Clear();

    internal IReadOnlyDictionary<string, object?> Snapshot() =>
        new ReadOnlyDictionary<string, object?>(Root.SnapshotValues());
}
