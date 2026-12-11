namespace Jaz;

public interface IRepl
{
    string Description { get; }

    string? HistoryDescription { get; }

    object? Initialize(ReplInitialization initialization);

    ValueTask<ExecResult> ExecuteAsync(
        object? state,
        string source,
        string codeId,
        CancellationToken cancellationToken = default);

    IReadOnlyDictionary<string, object?> GetNamespace(object? state);

    void AddToNamespace(
        object? state,
        IReadOnlyDictionary<string, object?> entries);

    void DropFromNamespace(
        object? state,
        IEnumerable<string> names,
        IEnumerable<string>? allowMissing = null);

    void UpdateHistory(
        object? state,
        LlmResponse response,
        ExecResult result);
}

public interface IRepl<TState> : IRepl
{
    new TState Initialize(ReplInitialization initialization);

    ValueTask<ExecResult> ExecuteAsync(
        TState state,
        string source,
        string codeId,
        CancellationToken cancellationToken = default);

    IReadOnlyDictionary<string, object?> GetNamespace(TState state);

    void AddToNamespace(
        TState state,
        IReadOnlyDictionary<string, object?> entries);

    void DropFromNamespace(
        TState state,
        IEnumerable<string> names,
        IEnumerable<string>? allowMissing = null);

    void UpdateHistory(
        TState state,
        LlmResponse response,
        ExecResult result);

    object? IRepl.Initialize(ReplInitialization initialization) =>
        Initialize(initialization);

    ValueTask<ExecResult> IRepl.ExecuteAsync(
        object? state,
        string source,
        string codeId,
        CancellationToken cancellationToken) =>
        ExecuteAsync(
            state is TState typed ? typed : throw new InvalidOperationException("The REPL state does not match the implementation state type."),
            source,
            codeId,
            cancellationToken);

    IReadOnlyDictionary<string, object?> IRepl.GetNamespace(object? state) =>
        GetNamespace(
            state is TState typed
                ? typed
                : throw new InvalidOperationException("The REPL state does not match the implementation state type."));

    void IRepl.AddToNamespace(
        object? state,
        IReadOnlyDictionary<string, object?> entries) =>
        AddToNamespace(
            state is TState typed
                ? typed
                : throw new InvalidOperationException("The REPL state does not match the implementation state type."),
            entries);

    void IRepl.DropFromNamespace(
        object? state,
        IEnumerable<string> names,
        IEnumerable<string>? allowMissing) =>
        DropFromNamespace(
            state is TState typed
                ? typed
                : throw new InvalidOperationException("The REPL state does not match the implementation state type."),
            names,
            allowMissing);

    void IRepl.UpdateHistory(object? state, LlmResponse response, ExecResult result) =>
        UpdateHistory(
            state is TState typed
                ? typed
                : throw new InvalidOperationException("The REPL state does not match the implementation state type."),
            response,
            result);
}
