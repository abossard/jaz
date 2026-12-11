namespace Jaz;

public sealed record InputAddRecord(string Name, object? Value);

public sealed record InputDropRecord(string Name, Optional<object?> Value);

public sealed record ResolvedInputEdits
{
    public ResolvedInputEdits(
        IReadOnlyList<InputAddRecord> adds,
        IReadOnlyList<InputDropRecord> drops)
    {
        Adds = Array.AsReadOnly((adds ?? throw new ArgumentNullException(nameof(adds))).ToArray());
        Drops = Array.AsReadOnly((drops ?? throw new ArgumentNullException(nameof(drops))).ToArray());
    }

    public IReadOnlyList<InputAddRecord> Adds { get; init; }

    public IReadOnlyList<InputDropRecord> Drops { get; init; }

    public static ResolvedInputEdits Empty { get; } =
        new(Array.Empty<InputAddRecord>(), Array.Empty<InputDropRecord>());
}

public sealed record MessageDropRecord(
    JazMessage Message,
    int Position,
    bool Persistent);

public sealed record MessageAddRecord
{
    public MessageAddRecord(
        IReadOnlyList<JazMessage> messages,
        int position,
        bool persistent)
    {
        Messages = Array.AsReadOnly(
            (messages ?? throw new ArgumentNullException(nameof(messages))).ToArray());
        Position = position;
        Persistent = persistent;
    }

    public IReadOnlyList<JazMessage> Messages { get; init; }

    public int Position { get; init; }

    public bool Persistent { get; init; }
}

public sealed record ResolvedMessageEdits
{
    public ResolvedMessageEdits(
        IReadOnlyList<MessageDropRecord> drops,
        IReadOnlyList<MessageAddRecord> adds)
    {
        Drops = Array.AsReadOnly((drops ?? throw new ArgumentNullException(nameof(drops))).ToArray());
        Adds = Array.AsReadOnly((adds ?? throw new ArgumentNullException(nameof(adds))).ToArray());
    }

    public IReadOnlyList<MessageDropRecord> Drops { get; init; }

    public IReadOnlyList<MessageAddRecord> Adds { get; init; }

    public static ResolvedMessageEdits Empty { get; } =
        new(Array.Empty<MessageDropRecord>(), Array.Empty<MessageAddRecord>());
}

public sealed record CodeInsertRecord(string Text, int Position);

public sealed record CodeDeleteRecord(int Start, int End, string Text);

public sealed record ResolvedCodeEdits
{
    public ResolvedCodeEdits(
        IReadOnlyList<CodeInsertRecord> inserts,
        IReadOnlyList<CodeDeleteRecord> deletes)
    {
        Inserts = Array.AsReadOnly(
            (inserts ?? throw new ArgumentNullException(nameof(inserts))).ToArray());
        Deletes = Array.AsReadOnly(
            (deletes ?? throw new ArgumentNullException(nameof(deletes))).ToArray());
    }

    public IReadOnlyList<CodeInsertRecord> Inserts { get; init; }

    public IReadOnlyList<CodeDeleteRecord> Deletes { get; init; }

    public static ResolvedCodeEdits Empty { get; } =
        new(Array.Empty<CodeInsertRecord>(), Array.Empty<CodeDeleteRecord>());
}

public sealed record NamespaceAddRecord(string Name, object? Value);

public sealed record NamespaceDropRecord(string Name, Optional<object?> Value);

public sealed record ResolvedNamespaceEdits
{
    public ResolvedNamespaceEdits(
        IReadOnlyList<NamespaceAddRecord> adds,
        IReadOnlyList<NamespaceDropRecord> drops)
    {
        Adds = Array.AsReadOnly((adds ?? throw new ArgumentNullException(nameof(adds))).ToArray());
        Drops = Array.AsReadOnly((drops ?? throw new ArgumentNullException(nameof(drops))).ToArray());
    }

    public IReadOnlyList<NamespaceAddRecord> Adds { get; init; }

    public IReadOnlyList<NamespaceDropRecord> Drops { get; init; }

    public static ResolvedNamespaceEdits Empty { get; } =
        new(Array.Empty<NamespaceAddRecord>(), Array.Empty<NamespaceDropRecord>());
}
