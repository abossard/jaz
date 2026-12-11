using System.Collections.ObjectModel;

namespace Jaz;

public sealed record HookDispatchResult<T>(T Event, IReadOnlyList<HookEffect> Effects)
    where T : HookEvent;

public sealed class HookDispatcher
{
    private readonly JazConfig _config;
    private readonly string _invokeId;
    private readonly int _depth;
    private readonly IReadOnlyDictionary<string, object?> _scope;
    private readonly ReadOnlyCollection<Hook> _hooks;
    private readonly List<Exception> _aborts = [];
    private ReadOnlyDictionary<string, object?> _blackboard;

    public HookDispatcher(
        JazConfig config,
        string invokeId,
        int depth,
        IReadOnlyDictionary<string, object?> scope,
        IEnumerable<Hook> hooks,
        IReadOnlyDictionary<string, object?>? callerMetadata = null)
    {
        _config = config;
        _invokeId = invokeId;
        _depth = depth;
        _scope = new ReadOnlyDictionary<string, object?>(
            new Dictionary<string, object?>(scope, StringComparer.Ordinal));
        _hooks = Array.AsReadOnly(hooks.ToArray());
        _blackboard = SeedBlackboard(_hooks, callerMetadata);
    }

    public IReadOnlyList<Hook> Hooks => _hooks;

    public IReadOnlyDictionary<string, object?> Blackboard => _blackboard;

    public HookDispatchResult<T> Emit<T>(T @event, bool unwinding = false)
        where T : HookEvent
    {
        ArgumentNullException.ThrowIfNull(@event);

        T stamped = (T)(@event with
        {
            Config = _config,
            InvokeId = _invokeId,
            Depth = _depth,
            Scope = _scope,
            Hooks = _hooks,
            Blackboard = _blackboard,
            Timestamp = DateTimeOffset.UtcNow
        });

        List<HookEffect> effects = [];
        foreach (Hook hook in _hooks)
        {
            CollectEffects(effects, hook.OnAny(stamped), stamped, unwinding);
            CollectEffects(effects, DispatchTyped(hook, stamped), stamped, unwinding);
        }

        ApplyBlackboardWrites(effects);
        return new HookDispatchResult<T>(stamped, effects.Where(static effect => effect is not BlackboardWriteEffect).ToArray());
    }

    public Exception CombineAborts(IReadOnlyList<AbortEffect> aborts)
    {
        ArgumentNullException.ThrowIfNull(aborts);
        Exception exception = aborts.Count switch
        {
            0 => throw new ArgumentException("At least one abort is required.", nameof(aborts)),
            1 => aborts[0].Exception,
            _ => new AggregateException(aborts.Select(static abort => abort.Exception))
        };
        _aborts.Add(exception);
        return exception;
    }

    public bool IsAbort(Exception exception) =>
        _aborts.Any(abort => ReferenceEquals(abort, exception));

    private void CollectEffects(
        ICollection<HookEffect> destination,
        IEnumerable<HookEffect> effects,
        HookEvent @event,
        bool unwinding)
    {
        if (effects is null)
        {
            throw new InvalidOperationException("A hook event handler cannot return null.");
        }

        foreach (HookEffect effect in effects)
        {
            if (effect is null)
            {
                throw new InvalidOperationException("A hook event handler cannot return a null effect.");
            }

            if (IsValid(@event, effect))
            {
                destination.Add(effect);
                continue;
            }

            if (!unwinding)
            {
                throw new InvalidEffectException($"{effect.GetType().Name} is not valid at {@event.GetType().Name}.");
            }

            Console.Error.WriteLine(
                $"JAZ hook dropped invalid {effect.GetType().Name} while unwinding {@event.GetType().Name}.");
        }
    }

    private static IEnumerable<HookEffect> DispatchTyped(Hook hook, HookEvent @event) =>
        @event switch
        {
            InvokeEnter value => hook.OnInvokeEnter(value),
            InvokeSend value => hook.OnInvokeSend(value),
            InvokeComplete value => hook.OnInvokeComplete(value),
            InvokeExit value => hook.OnInvokeExit(value),
            LlmQueryEnter value => hook.OnLlmQueryEnter(value),
            LlmQuerySend value => hook.OnLlmQuerySend(value),
            LlmQueryComplete value => hook.OnLlmQueryComplete(value),
            LlmQueryRetry value => hook.OnLlmQueryRetry(value),
            LlmQueryExit value => hook.OnLlmQueryExit(value),
            ReplExecEnter value => hook.OnReplExecEnter(value),
            ReplExecSend value => hook.OnReplExecSend(value),
            ReplExecComplete value => hook.OnReplExecComplete(value),
            ReplExecExit value => hook.OnReplExecExit(value),
            _ => throw new ArgumentOutOfRangeException(nameof(@event))
        };

    private static bool IsValid(HookEvent @event, HookEffect effect)
    {
        if (effect is BlackboardWriteEffect)
        {
            return true;
        }

        return @event switch
        {
            InvokeEnter => effect is AbortEffect or AddInputsEffect or DropInputsEffect or DisableRecursionEffect or WithholdReplHistoryEffect,
            InvokeSend => effect is AbortEffect or SupplyInvokeResultEffect,
            InvokeComplete => effect is AbortEffect or ModifyInvokeResultEffect,
            InvokeExit => false,
            LlmQueryEnter => effect is AbortEffect or AddMessagesEffect or DropMessagesEffect,
            LlmQuerySend => effect is AbortEffect or SupplyLlmResponseEffect,
            LlmQueryComplete => effect is AbortEffect or ModifyLlmResponseEffect,
            LlmQueryRetry => false,
            LlmQueryExit => effect is AbortEffect,
            ReplExecEnter => effect is AbortEffect or AddToNamespaceEffect or DropFromNamespaceEffect or InsertCodeEffect or DeleteCodeEffect,
            ReplExecSend => effect is AbortEffect or SupplyExecResultEffect,
            ReplExecComplete => effect is AbortEffect or ModifyExecResultEffect,
            ReplExecExit => effect is AbortEffect,
            _ => false
        };
    }

    private void ApplyBlackboardWrites(IReadOnlyList<HookEffect> effects)
    {
        Dictionary<string, object?> grouped = new(StringComparer.Ordinal);
        foreach (BlackboardWriteEffect write in effects.OfType<BlackboardWriteEffect>())
        {
            if (grouped.TryGetValue(write.Key, out object? existing))
            {
                if (!Equals(existing, write.Value))
                {
                    throw new BlackboardWriteConflictException($"Hooks wrote different values for blackboard key '{write.Key}' during one event.");
                }

                continue;
            }

            grouped.Add(write.Key, write.Value);
        }

        if (grouped.Count == 0)
        {
            return;
        }

        Dictionary<string, object?> next = new(_blackboard, StringComparer.Ordinal);
        foreach (KeyValuePair<string, object?> pair in grouped)
        {
            next[pair.Key] = pair.Value;
        }

        _blackboard = new ReadOnlyDictionary<string, object?>(next);
    }

    private static ReadOnlyDictionary<string, object?> SeedBlackboard(
        IReadOnlyList<Hook> hooks,
        IReadOnlyDictionary<string, object?>? callerMetadata)
    {
        Dictionary<string, object?> board = new(StringComparer.Ordinal);
        HashSet<string> reserved = new(StringComparer.Ordinal);
        bool reservesLlm = false;
        bool reservesExec = false;
        bool reservesInvoke = false;
        HashSet<string> input = new(StringComparer.Ordinal);
        HashSet<string> @namespace = new(StringComparer.Ordinal);
        HashSet<string> responseFields = new(StringComparer.Ordinal);

        foreach (Hook hook in hooks)
        {
            foreach (string key in hook.ReservedBlackboardKeys)
            {
                if (!reserved.Add(key))
                {
                    throw new HookActivationException($"More than one hook reserves blackboard key '{key}'.");
                }
            }

            ReserveUnique(input, hook.ReservedInputNames, "input");
            ReserveUnique(@namespace, hook.ReservedNamespaceNames, "namespace");
            ReserveUnique(responseFields, hook.ReservedLlmResponseFields, "LLM response");
            reservesLlm = ReserveBool(reservesLlm, hook.ReservesLlmResponse, "LLM response supply");
            reservesExec = ReserveBool(reservesExec, hook.ReservesExecReturn, "REPL result");
            reservesInvoke = ReserveBool(reservesInvoke, hook.ReservesInvokeReturn, "invoke result");

            foreach (KeyValuePair<string, object?> pair in hook.BlackboardSeed)
            {
                if (board.TryGetValue(pair.Key, out object? existing) && !Equals(existing, pair.Value))
                {
                    throw new BlackboardSeedConflictException($"Active hooks seed different values for blackboard key '{pair.Key}'.");
                }

                board[pair.Key] = pair.Value;
            }
        }

        if (callerMetadata is not null)
        {
            foreach (KeyValuePair<string, object?> pair in callerMetadata)
            {
                board[pair.Key] = pair.Value;
            }
        }

        return new ReadOnlyDictionary<string, object?>(board);
    }

    private static void ReserveUnique(HashSet<string> target, IEnumerable<string> names, string category)
    {
        foreach (string name in names)
        {
            if (!target.Add(name))
            {
                throw new HookActivationException($"More than one hook reserves {category} name '{name}'.");
            }
        }
    }

    private static bool ReserveBool(bool current, bool next, string category)
    {
        if (current && next)
        {
            throw new HookActivationException($"More than one hook reserves {category}.");
        }

        return current || next;
    }
}
