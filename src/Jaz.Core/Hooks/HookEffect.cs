using System.Collections.ObjectModel;
using System.Text.Json;

namespace Jaz;

public abstract record HookEffect;

public sealed record AbortEffect : HookEffect
{
    public AbortEffect(Exception exception) =>
        Exception = exception ?? throw new ArgumentNullException(nameof(exception));

    public Exception Exception { get; init; }
}

public sealed record AddInputsEffect : HookEffect
{
    public AddInputsEffect(IReadOnlyDictionary<string, object?> inputs)
    {
        Inputs = new ReadOnlyDictionary<string, object?>(
            new Dictionary<string, object?>(inputs ?? throw new ArgumentNullException(nameof(inputs)), StringComparer.Ordinal));
    }

    public IReadOnlyDictionary<string, object?> Inputs { get; init; }
}

public sealed record DropInputsEffect : HookEffect
{
    public DropInputsEffect(IEnumerable<string> names, IEnumerable<string>? allowMissing = null)
    {
        Names = Array.AsReadOnly((names ?? throw new ArgumentNullException(nameof(names))).ToArray());
        AllowMissing = (allowMissing ?? []).ToHashSet(StringComparer.Ordinal);
    }

    public IReadOnlyList<string> Names { get; init; }

    public IReadOnlySet<string> AllowMissing { get; init; }
}

public sealed record DisableRecursionEffect : HookEffect;

public sealed record WithholdReplHistoryEffect : HookEffect;

public sealed record SupplyInvokeResultEffect : HookEffect
{
    public SupplyInvokeResultEffect(TerminalExecResult result) =>
        Result = result ?? throw new ArgumentNullException(nameof(result));

    public TerminalExecResult Result { get; init; }
}

public sealed record ModifyInvokeResultEffect : HookEffect
{
    public ModifyInvokeResultEffect(TerminalExecResult result) =>
        Result = result ?? throw new ArgumentNullException(nameof(result));

    public TerminalExecResult Result { get; init; }
}

public sealed record AddMessagesEffect : HookEffect
{
    public AddMessagesEffect(
        IEnumerable<JazMessage> messages,
        bool persistent = false,
        int? position = null)
    {
        Messages = Array.AsReadOnly((messages ?? throw new ArgumentNullException(nameof(messages))).ToArray());
        Persistent = persistent;
        Position = position;
    }

    public IReadOnlyList<JazMessage> Messages { get; init; }

    public bool Persistent { get; init; }

    public int? Position { get; init; }
}

public sealed record DropMessagesEffect : HookEffect
{
    public DropMessagesEffect(IEnumerable<int> positions, bool persistent = false)
    {
        Positions = Array.AsReadOnly((positions ?? throw new ArgumentNullException(nameof(positions))).ToArray());
        Persistent = persistent;
    }

    public IReadOnlyList<int> Positions { get; init; }

    public bool Persistent { get; init; }
}

public sealed record SupplyLlmResponseEffect(LlmResponse Response) : HookEffect;

public sealed record ModifyLlmResponseEffect : HookEffect
{
    public Optional<string?> Content { get; init; }

    public Optional<long?> PromptTokens { get; init; }

    public Optional<long?> CompletionTokens { get; init; }

    public Optional<long?> CachedTokens { get; init; }

    public Optional<decimal?> CostUsd { get; init; }

    public Optional<IReadOnlyDictionary<string, JsonElement>?> Extra { get; init; }

    public Optional<JsonElement?> RawResponse { get; init; }
}

public sealed record AddToNamespaceEffect : HookEffect
{
    public AddToNamespaceEffect(IReadOnlyDictionary<string, object?> entries)
    {
        Entries = new ReadOnlyDictionary<string, object?>(
            new Dictionary<string, object?>(entries ?? throw new ArgumentNullException(nameof(entries)), StringComparer.Ordinal));
    }

    public IReadOnlyDictionary<string, object?> Entries { get; init; }
}

public sealed record DropFromNamespaceEffect : HookEffect
{
    public DropFromNamespaceEffect(IEnumerable<string> names, IEnumerable<string>? allowMissing = null)
    {
        Names = Array.AsReadOnly((names ?? throw new ArgumentNullException(nameof(names))).ToArray());
        AllowMissing = (allowMissing ?? []).ToHashSet(StringComparer.Ordinal);
    }

    public IReadOnlyList<string> Names { get; init; }

    public IReadOnlySet<string> AllowMissing { get; init; }
}

public sealed record InsertCodeEffect(string Text, int Position = int.MaxValue) : HookEffect;

public sealed record DeleteCodeEffect(int Start, int End) : HookEffect;

public sealed record SupplyExecResultEffect(ExecResult Result) : HookEffect;

public sealed record ModifyExecResultEffect(ExecResult Result) : HookEffect;

public sealed record BlackboardWriteEffect : HookEffect
{
    public BlackboardWriteEffect(string key, object? value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        Key = key;
        Value = value;
    }

    public string Key { get; init; }

    public object? Value { get; init; }
}
