using System.Collections.ObjectModel;
using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Text;

namespace Jaz;

public static class AgentLoop
{
    public static ValueTask<object?> RunAsync(
        InvokeRequest request,
        ReplExecutionMode executionMode,
        params Hook[] hooks) =>
        RunAsync(request, hooks, executionMode, cancellationToken: default);

    internal static ValueTask<object?> RunAsync(
        InvokeRequest request,
        IReadOnlyList<Hook> hooks,
        ReplExecutionMode executionMode,
        CancellationToken cancellationToken) =>
        RunCoreAsync(
            request,
            hooks,
            executionMode,
            cancellationToken,
            ParentFromCurrentContext(),
            propagatingConfig: null);

    private static AgentExecutionContext.AgentFrameSnapshot ParentFromCurrentContext()
    {
        AgentExecutionContext.AgentFrameSnapshot snapshot = AgentExecutionContext.Snapshot();
        return snapshot.InvokeId is null
            ? new AgentExecutionContext.AgentFrameSnapshot(null, null, 0, -1)
            : snapshot;
    }

    private static async ValueTask<object?> RunCoreAsync(
        InvokeRequest request,
        IReadOnlyList<Hook> explicitHooks,
        ReplExecutionMode executionMode,
        CancellationToken cancellationToken,
        AgentExecutionContext.AgentFrameSnapshot parent,
        JazConfig? propagatingConfig)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(explicitHooks);
        cancellationToken.ThrowIfCancellationRequested();

        IReadOnlyDictionary<string, object?> scope = JazScope.Snapshot();
        ValidateInputs(request.Inputs, scope);

        JazConfig ambientConfig = propagatingConfig ?? ConfigRuntime.GetConfig();
        JazConfig config = request.ConfigOverride?.Apply(ambientConfig) ?? ambientConfig;
        string invokeId = Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);
        int depth = parent.Depth + 1;
        List<Hook> localHooks = [.. request.LocalHooks, .. explicitHooks];
        List<Hook> ambientHooks = [.. HookContext.Current.Hooks];

        using IDisposable localHookScope = HookContext.EnterLocal(localHooks);
        HookDispatcher dispatcher = new(
            config,
            invokeId,
            depth,
            scope,
            ambientHooks.Concat(localHooks),
            request.Metadata);
        using IDisposable frame = AgentExecutionContext.EnterInvoke(invokeId, parent.InvokeId, depth);
        JazThread? thread = request.Thread;
        if (thread is not null)
        {
            thread.Enter(executionMode);
        }

        try
        {
            return await RunActiveAsync(
                    request,
                    config,
                    ambientConfig,
                    scope,
                    invokeId,
                    depth,
                    parent,
                    executionMode,
                    dispatcher,
                    thread,
                    cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            thread?.Exit();
        }
    }

    private static async ValueTask<object?> RunActiveAsync(
        InvokeRequest request,
        JazConfig config,
        JazConfig propagatingConfig,
        IReadOnlyDictionary<string, object?> scope,
        string invokeId,
        int depth,
        AgentExecutionContext.AgentFrameSnapshot parent,
        ReplExecutionMode executionMode,
        HookDispatcher dispatcher,
        JazThread? thread,
        CancellationToken cancellationToken)
    {
        bool invokeExitEmitted = false;
        try
        {
            HookDispatchResult<InvokeEnter> entered = dispatcher.Emit(new InvokeEnter
            {
                ParentInvokeId = parent.InvokeId,
                ParentReplIteration = parent.Iteration >= 0 ? parent.Iteration : null,
                Inputs = request.Inputs
            });
            ThrowAborts(dispatcher, entered.Effects);

            InputPlan inputPlan = ApplyInputEffects(request.Inputs, entered.Effects);
            bool recursionDisabled = entered.Effects.OfType<DisableRecursionEffect>().Any();
            bool historyWithheld = entered.Effects.OfType<WithholdReplHistoryEffect>().Any();
            HookDispatchResult<InvokeSend> sent = dispatcher.Emit(new InvokeSend
            {
                Inputs = inputPlan.Inputs,
                InputEdits = inputPlan.Edits,
                RecursionDisabled = recursionDisabled,
                ReplHistoryWithheld = historyWithheld
            });
            ThrowAborts(dispatcher, sent.Effects);

            TerminalExecResult? supplied = FoldTerminalSupplies(
                sent.Effects.OfType<SupplyInvokeResultEffect>().Select(static effect => effect.Result).ToList());
            if (supplied is not null)
            {
                TerminalExecResult finalSupplied = await CompleteInvokeAsync(
                        dispatcher,
                        supplied,
                        cancellationToken)
                    .ConfigureAwait(false);
                invokeExitEmitted = true;
                HookDispatchResult<InvokeExit> invokeExit = EmitInvokeCompleted(dispatcher, finalSupplied);
                ThrowAborts(dispatcher, invokeExit.Effects);
                return Materialize(finalSupplied);
            }

            int invocationIteration = -1;
            SubinvokeBinding? subinvoke = null;
            Func<InvokeRequest, CancellationToken, ValueTask<object?>> childInvoker =
                (childRequest, childToken) =>
                    InvokeChildAsync(
                        childRequest,
                        childToken,
                        propagatingConfig,
                        scope,
                        invokeId,
                        depth,
                        () => invocationIteration,
                        executionMode);
            if (thread?.IsOpen == true && thread.BindsSubinvoke)
            {
                SubinvokeBinding relay = thread.Subinvoke
                    ?? throw new InvalidOperationException("The open JAZ thread lost its sub-invoke binding.");
                relay.Retarget(
                    recursionDisabled
                        ? static (_, _) => throw new RecursionLimitException(
                        "Sub-invocation is disabled for this turn.")
                        : childInvoker);
                subinvoke = recursionDisabled ? null : relay;
            }
            else if (!recursionDisabled)
            {
                string subinvokeName = executionMode == ReplExecutionMode.Asynchronous ? "ainvoke" : "invoke";
                subinvoke = new SubinvokeBinding(subinvokeName, executionMode, childInvoker);
            }

            object? state;
            IRepl repl;
            IProtocol protocol;
            List<JazMessage> messages;
            bool continuing = thread?.IsOpen == true;
            if (continuing)
            {
                state = thread!.State;
                repl = thread.Repl ?? throw new InvalidOperationException("The open JAZ thread has no REPL.");
                protocol = thread.Protocol ?? throw new InvalidOperationException("The open JAZ thread has no protocol.");
                Dictionary<string, object?> namespaceEntries = new(scope, StringComparer.Ordinal);
                foreach (KeyValuePair<string, object?> pair in inputPlan.Inputs)
                {
                    namespaceEntries[pair.Key] = pair.Value;
                }

                repl.AddToNamespace(state, new ReadOnlyDictionary<string, object?>(namespaceEntries));
                IReadOnlyList<JazMessage> opener = protocol.RenderInitial(new ProtocolInitialContext(
                    inputPlan.Inputs,
                    scope,
                    repl.Description,
                    historyWithheld ? null : repl.HistoryDescription,
                    subinvoke,
                    executionMode));
                foreach (JazMessage message in opener.Where(static message => message.Role != MessageRole.System))
                {
                    thread.AddMessage(Stamp(message, invokeId, -1, null, MessageProvenance.Caller));
                }

                messages = thread.Messages.ToList();
            }
            else
            {
                repl = config.Repl;
                protocol = config.Protocol;
                state = repl.Initialize(new ReplInitialization(
                    inputPlan.Inputs,
                    scope,
                    subinvoke,
                    invokeId,
                    historyWithheld,
                    executionMode));
                IReadOnlyList<JazMessage> opener = protocol.RenderInitial(new ProtocolInitialContext(
                    inputPlan.Inputs,
                    scope,
                    repl.Description,
                    historyWithheld ? null : repl.HistoryDescription,
                    subinvoke,
                    executionMode));
                messages = opener.Select(message =>
                    Stamp(message, invokeId, -1, null, message.Role == MessageRole.System
                        ? MessageProvenance.System
                        : MessageProvenance.Caller)).ToList();
                thread?.Open(state, repl, protocol, messages, subinvoke);
            }

            int iteration = 0;
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                AgentExecutionContext.SetIteration(iteration);
                invocationIteration = iteration;
                QueryResult query = await QueryAsync(
                        dispatcher,
                        config.Llm,
                        messages,
                        iteration,
                        cancellationToken)
                    .ConfigureAwait(false);
                LlmResponse response = query.Response;

                if (query.PersistentMessages.Count != messages.Count ||
                    !query.PersistentMessages.SequenceEqual(messages, ReferenceEqualityComparer.Instance))
                {
                    List<JazMessage> stamped = query.PersistentMessages.Select((message, _) =>
                        message.Sidecar is null
                            ? Stamp(message, invokeId, iteration, null, MessageProvenance.Hook)
                            : message).ToList();
                    ReplaceMessages(thread, messages, stamped);
                }

                JazMessage assistant = Stamp(
                    new JazMessage(MessageRole.Assistant, response.Content, MessageProvenance.Model),
                    invokeId,
                    iteration,
                    thread?.Steps,
                    MessageProvenance.Model);
                messages.Add(assistant);
                thread?.AddMessage(assistant);

                string code = protocol.Parse(response);
                ExecResult exec = await ExecuteAsync(
                        dispatcher,
                        repl,
                        state,
                        code,
                        thread?.NextStep() ?? iteration,
                        iteration,
                        cancellationToken)
                    .ConfigureAwait(false);
                repl.UpdateHistory(state, response, exec);

                if (exec is Continue continuation)
                {
                    JazMessage observation = protocol.RenderObservation(continuation);
                    JazMessage stampedObservation = Stamp(
                        observation,
                        invokeId,
                        iteration,
                        thread?.Steps is int threadSteps ? threadSteps - 1 : iteration,
                        MessageProvenance.Observation);
                    messages.Add(stampedObservation);
                    thread?.AddMessage(stampedObservation);
                    iteration++;
                    continue;
                }

                if (exec is TerminalExecResult terminal)
                {
                    TerminalExecResult final = await CompleteInvokeAsync(
                            dispatcher,
                            terminal,
                            cancellationToken)
                        .ConfigureAwait(false);
                    invokeExitEmitted = true;
                    HookDispatchResult<InvokeExit> invokeExit = EmitInvokeCompleted(dispatcher, final);
                    ThrowAborts(dispatcher, invokeExit.Effects);
                    return Materialize(final);
                }

                throw new InvalidOperationException("The REPL returned an unknown execution result.");
            }
        }
        catch (Exception exception)
        {
            if (!invokeExitEmitted)
            {
                dispatcher.Emit(new InvokeExit
                {
                    Outcome = dispatcher.IsAbort(exception)
                        ? new Aborted(exception)
                        : new Failed(exception)
                }, unwinding: true);
            }

            ExceptionDispatchInfo.Capture(exception).Throw();
            throw;
        }
    }

    private static ValueTask<TerminalExecResult> CompleteInvokeAsync(
        HookDispatcher dispatcher,
        TerminalExecResult raw,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        HookDispatchResult<InvokeComplete> completed = dispatcher.Emit(new InvokeComplete
        {
            Result = raw
        });
        ThrowAborts(dispatcher, completed.Effects);
        TerminalExecResult result = FoldTerminalModifications(
            raw,
            completed.Effects.OfType<ModifyInvokeResultEffect>().Select(static effect => effect.Result).ToList());

        return new ValueTask<TerminalExecResult>(result);
    }

    private static HookDispatchResult<InvokeExit> EmitInvokeCompleted(
        HookDispatcher dispatcher,
        TerminalExecResult result) =>
        dispatcher.Emit(new InvokeExit
        {
            Outcome = new Completed<TerminalExecResult>(result)
        });

    private static object? Materialize(TerminalExecResult result) =>
        result switch
        {
            Return returned => returned.Value,
            Raise raised => throw raised.Exception,
            _ => throw new InvalidOperationException("An invoke completed without a terminal result.")
        };

    private static async ValueTask<object?> InvokeChildAsync(
        InvokeRequest request,
        CancellationToken cancellationToken,
        JazConfig propagatingConfig,
        IReadOnlyDictionary<string, object?> parentScope,
        string parentInvokeId,
        int parentDepth,
        Func<int> parentIteration,
        ReplExecutionMode executionMode)
    {
        using IDisposable scope = JazScope.EnterInherited(parentScope);
        AgentExecutionContext.AgentFrameSnapshot parent = new(
            parentInvokeId,
            null,
            parentDepth,
            parentIteration());
        return await RunCoreAsync(
                request,
                Array.Empty<Hook>(),
                executionMode,
                cancellationToken,
                parent,
                propagatingConfig)
            .ConfigureAwait(false);
    }

    private static async ValueTask<QueryResult> QueryAsync(
        HookDispatcher dispatcher,
        ILlm llm,
        IReadOnlyList<JazMessage> messages,
        int iteration,
        CancellationToken cancellationToken)
    {
        bool exitEmitted = false;
        try
        {
            HookDispatchResult<LlmQueryEnter> entered = dispatcher.Emit(new LlmQueryEnter
            {
                Messages = messages,
                Iteration = iteration
            });
            ThrowAborts(dispatcher, entered.Effects);
            MessagePlan plan = ApplyMessageEffects(messages, entered.Effects);

            HookDispatchResult<LlmQuerySend> sent = dispatcher.Emit(new LlmQuerySend
            {
                Messages = plan.Shown,
                Iteration = iteration,
                MessageEdits = plan.Edits
            });
            ThrowAborts(dispatcher, sent.Effects);

            LlmResponse raw;
            IReadOnlyList<LlmResponse> supplied = sent.Effects.OfType<SupplyLlmResponseEffect>()
                .Select(static effect => effect.Response)
                .ToArray();
            if (supplied.Count > 0)
            {
                raw = FoldLlmSupplies(supplied);
            }
            else
            {
                using IDisposable observer = LlmRetryObserver.Push(observation =>
                    dispatcher.Emit(new LlmQueryRetry
                    {
                        Exception = observation.Exception,
                        FailureKind = observation.FailureKind,
                        Attempt = observation.Attempt,
                        Delay = observation.Delay,
                        Iteration = iteration
                    }));
                raw = await llm.CompleteAsync(plan.Shown, cancellationToken).ConfigureAwait(false);
            }

            HookDispatchResult<LlmQueryComplete> completed = dispatcher.Emit(new LlmQueryComplete
            {
                Response = raw,
                Iteration = iteration
            });
            ThrowAborts(dispatcher, completed.Effects);
            LlmResponse final = ApplyLlmModifications(raw, completed.Effects.OfType<ModifyLlmResponseEffect>());

            exitEmitted = true;
            HookDispatchResult<LlmQueryExit> exited = dispatcher.Emit(new LlmQueryExit
            {
                Outcome = new Completed<LlmResponse>(final),
                Iteration = iteration
            });
            ThrowAborts(dispatcher, exited.Effects);
            return new QueryResult(final, plan.Persistent, plan.Edits);
        }
        catch (Exception exception)
        {
            if (!exitEmitted)
            {
                EmitAbnormalLlmExit(dispatcher, iteration, exception);
            }

            ExceptionDispatchInfo.Capture(exception).Throw();
            throw;
        }
    }

    private static async ValueTask<ExecResult> ExecuteAsync(
        HookDispatcher dispatcher,
        IRepl repl,
        object? state,
        string code,
        int stepId,
        int iteration,
        CancellationToken cancellationToken)
    {
        bool exitEmitted = false;
        try
        {
            IReadOnlyDictionary<string, object?> namespaceSnapshot = Snapshot(repl.GetNamespace(state));
            HookDispatchResult<ReplExecEnter> entered = dispatcher.Emit(new ReplExecEnter
            {
                Iteration = iteration,
                Code = code,
                Namespace = namespaceSnapshot
            });
            ThrowAborts(dispatcher, entered.Effects);
            NamespacePlan namespacePlan = ApplyNamespaceEffects(namespaceSnapshot, entered.Effects);
            repl.DropFromNamespace(state, namespacePlan.DroppedNames, namespacePlan.AllowMissing);
            repl.AddToNamespace(state, namespacePlan.Additions);
            CodePlan codePlan = ApplyCodeEffects(code, entered.Effects);
            IReadOnlyDictionary<string, object?> committedNamespace = Snapshot(repl.GetNamespace(state));

            HookDispatchResult<ReplExecSend> sent = dispatcher.Emit(new ReplExecSend
            {
                Iteration = iteration,
                Code = codePlan.Code,
                Namespace = committedNamespace,
                CodeEdits = codePlan.Edits,
                NamespaceEdits = namespacePlan.Edits
            });
            ThrowAborts(dispatcher, sent.Effects);

            ExecResult raw;
            IReadOnlyList<ExecResult> supplied = sent.Effects.OfType<SupplyExecResultEffect>()
                .Select(static effect => effect.Result)
                .ToArray();
            if (supplied.Count > 0)
            {
                raw = FoldExecResults(null, supplied);
            }
            else
            {
                using IDisposable codeScope = AgentExecutionContext.EnterCode();
                raw = await repl.ExecuteAsync(
                        state,
                        codePlan.Code,
                        stepId.ToString(CultureInfo.InvariantCulture),
                        cancellationToken)
                    .ConfigureAwait(false);
            }

            HookDispatchResult<ReplExecComplete> completed = dispatcher.Emit(new ReplExecComplete
            {
                Iteration = iteration,
                ExecResult = raw
            });
            ThrowAborts(dispatcher, completed.Effects);
            ExecResult final = FoldExecResults(
                raw,
                completed.Effects.OfType<ModifyExecResultEffect>().Select(static effect => effect.Result).ToList());

            exitEmitted = true;
            HookDispatchResult<ReplExecExit> exited = dispatcher.Emit(new ReplExecExit
            {
                Iteration = iteration,
                Outcome = new Completed<ExecResult>(final)
            });
            ThrowAborts(dispatcher, exited.Effects);
            return final;
        }
        catch (Exception exception)
        {
            if (!exitEmitted)
            {
                EmitAbnormalReplExit(dispatcher, iteration, exception);
            }

            ExceptionDispatchInfo.Capture(exception).Throw();
            throw;
        }
    }

    private static void EmitAbnormalLlmExit(
        HookDispatcher dispatcher,
        int iteration,
        Exception exception)
    {
        HookDispatchResult<LlmQueryExit> exit = dispatcher.Emit(new LlmQueryExit
        {
            Outcome = dispatcher.IsAbort(exception) ? new Aborted(exception) : new Failed(exception),
            Iteration = iteration
        }, unwinding: true);
        ThrowExitAbortInto(dispatcher, exit.Effects, exception);
    }

    private static void EmitAbnormalReplExit(
        HookDispatcher dispatcher,
        int iteration,
        Exception exception)
    {
        HookDispatchResult<ReplExecExit> exit = dispatcher.Emit(new ReplExecExit
        {
            Outcome = dispatcher.IsAbort(exception) ? new Aborted(exception) : new Failed(exception),
            Iteration = iteration
        }, unwinding: true);
        ThrowExitAbortInto(dispatcher, exit.Effects, exception);
    }

    private static void ThrowExitAbortInto(
        HookDispatcher dispatcher,
        IReadOnlyList<HookEffect> effects,
        Exception inFlight)
    {
        IReadOnlyList<AbortEffect> aborts = effects.OfType<AbortEffect>().ToArray();
        if (aborts.Count == 0)
        {
            return;
        }

        Exception abort = dispatcher.CombineAborts(aborts);
        throw new AggregateException(inFlight, abort);
    }

    private static void ThrowAborts(HookDispatcher dispatcher, IReadOnlyList<HookEffect> effects)
    {
        IReadOnlyList<AbortEffect> aborts = effects.OfType<AbortEffect>().ToArray();
        if (aborts.Count > 0)
        {
            throw dispatcher.CombineAborts(aborts);
        }
    }

    private static void ValidateInputs(
        IReadOnlyDictionary<string, object?> inputs,
        IReadOnlyDictionary<string, object?> scope)
    {
        JazScope.ValidateNames(inputs.Keys);
        string[] collisions = inputs.Keys.Where(scope.ContainsKey).Order(StringComparer.Ordinal).ToArray();
        if (collisions.Length > 0)
        {
            throw new ReplInputConflictException(
                $"Explicit inputs conflict with scoped names: {string.Join(", ", collisions)}.");
        }
    }

    private static InputPlan ApplyInputEffects(
        IReadOnlyDictionary<string, object?> original,
        IReadOnlyList<HookEffect> effects)
    {
        Dictionary<string, object?> values = new(original, StringComparer.Ordinal);
        Dictionary<string, Optional<object?>> drops = new(StringComparer.Ordinal);
        Dictionary<string, bool> allowMissing = new(StringComparer.Ordinal);
        foreach (DropInputsEffect effect in effects.OfType<DropInputsEffect>())
        {
            foreach (string name in effect.Names)
            {
                bool thisDropAllowsMissing = effect.AllowMissing.Contains(name);
                allowMissing[name] = allowMissing.GetValueOrDefault(name) || thisDropAllowsMissing;
            }
        }

        foreach (string name in allowMissing.Keys)
        {
            bool removedPresent = original.TryGetValue(name, out object? removed);
            if (!removedPresent && !allowMissing[name])
            {
                throw new MissingDropTargetException($"Input '{name}' cannot be dropped because it is absent.");
            }

            values.Remove(name);
            drops[name] = removedPresent ? Optional<object?>.Of(removed) : default;
        }

        Dictionary<string, object?> additions = new(StringComparer.Ordinal);
        foreach (AddInputsEffect effect in effects.OfType<AddInputsEffect>())
        {
            foreach (KeyValuePair<string, object?> pair in effect.Inputs)
            {
                if (pair.Key == "__builtins__")
                {
                    throw new KeyEditDeniedException("A hook cannot add the reserved '__builtins__' input.");
                }

                if (additions.TryGetValue(pair.Key, out object? existing) && !Equals(existing, pair.Value))
                {
                    throw new ReplInputConflictException($"Hooks add different values for input '{pair.Key}'.");
                }

                additions[pair.Key] = pair.Value;
                values[pair.Key] = pair.Value;
            }
        }

        List<InputAddRecord> addRecords = additions.OrderBy(static pair => pair.Key, StringComparer.Ordinal)
            .Select(static pair => new InputAddRecord(pair.Key, pair.Value))
            .ToList();
        List<InputDropRecord> dropRecords = drops.OrderBy(static pair => pair.Key, StringComparer.Ordinal)
            .Select(static pair => new InputDropRecord(
                pair.Key,
                pair.Value.IsSet ? pair.Value : default))
            .ToList();
        return new InputPlan(
            new ReadOnlyDictionary<string, object?>(values),
            new ResolvedInputEdits(addRecords, dropRecords));
    }

    private static MessagePlan ApplyMessageEffects(
        IReadOnlyList<JazMessage> original,
        IReadOnlyList<HookEffect> effects)
    {
        Dictionary<int, bool> drops = new();
        foreach (DropMessagesEffect effect in effects.OfType<DropMessagesEffect>())
        {
            foreach (int rawPosition in effect.Positions)
            {
                int position = ResolveIndex(rawPosition, original.Count, append: false);
                if (drops.TryGetValue(position, out bool wasPersistent))
                {
                    drops[position] = wasPersistent || effect.Persistent;
                }
                else
                {
                    drops.Add(position, effect.Persistent);
                }
            }
        }

        List<MessageInsertion> insertions = [];
        int hookOrder = 0;
        foreach (AddMessagesEffect effect in effects.OfType<AddMessagesEffect>())
        {
            int position = ResolveIndex(effect.Position, original.Count, append: true);
            insertions.Add(new MessageInsertion(position, hookOrder++, effect.Persistent, effect.Messages));
        }

        List<MessageInsertion> ordered = insertions
            .OrderBy(static insertion => insertion.Position)
            .ThenBy(static insertion => insertion.Persistent ? 0 : 1)
            .ThenBy(static insertion => insertion.Order)
            .ToList();
        List<JazMessage> shown = [];
        List<JazMessage> persistent = [];
        for (int position = 0; position <= original.Count; position++)
        {
            foreach (MessageInsertion insertion in ordered.Where(item => item.Position == position))
            {
                shown.AddRange(insertion.Messages);
                if (insertion.Persistent)
                {
                    persistent.AddRange(insertion.Messages);
                }
            }

            if (position == original.Count)
            {
                continue;
            }

            if (!drops.ContainsKey(position))
            {
                shown.Add(original[position]);
            }

            if (!drops.TryGetValue(position, out bool droppedPersistent) || !droppedPersistent)
            {
                persistent.Add(original[position]);
            }
        }

        List<MessageDropRecord> dropRecords = drops.OrderBy(static pair => pair.Key)
            .Select(pair => new MessageDropRecord(original[pair.Key], pair.Key, pair.Value))
            .ToList();
        List<MessageAddRecord> addRecords = ordered
            .Select(insertion => new MessageAddRecord(insertion.Messages, insertion.Position, insertion.Persistent))
            .ToList();
        return new MessagePlan(
            shown.AsReadOnly(),
            persistent.AsReadOnly(),
            new ResolvedMessageEdits(dropRecords, addRecords));
    }

    private static NamespacePlan ApplyNamespaceEffects(
        IReadOnlyDictionary<string, object?> original,
        IReadOnlyList<HookEffect> effects)
    {
        Dictionary<string, object?> current = new(original, StringComparer.Ordinal);
        Dictionary<string, Optional<object?>> dropped = new(StringComparer.Ordinal);
        HashSet<string> allowMissing = new(StringComparer.Ordinal);
        Dictionary<string, bool> requestedDrops = new(StringComparer.Ordinal);
        foreach (DropFromNamespaceEffect effect in effects.OfType<DropFromNamespaceEffect>())
        {
            foreach (string name in effect.Names)
            {
                bool permitsMissing = effect.AllowMissing.Contains(name);
                requestedDrops[name] = requestedDrops.GetValueOrDefault(name) || permitsMissing;
                if (permitsMissing)
                {
                    allowMissing.Add(name);
                }
            }
        }

        foreach (KeyValuePair<string, bool> requested in requestedDrops)
        {
            bool existed = original.TryGetValue(requested.Key, out object? value);
            if (!existed && !requested.Value)
            {
                throw new MissingDropTargetException(
                    $"Namespace name '{requested.Key}' cannot be dropped because it is absent.");
            }

            current.Remove(requested.Key);
            dropped[requested.Key] = existed ? Optional<object?>.Of(value) : default;
        }

        Dictionary<string, object?> added = new(StringComparer.Ordinal);
        foreach (AddToNamespaceEffect effect in effects.OfType<AddToNamespaceEffect>())
        {
            foreach (KeyValuePair<string, object?> pair in effect.Entries)
            {
                if (pair.Key == "__builtins__")
                {
                    throw new KeyEditDeniedException("A hook cannot edit the reserved '__builtins__' name.");
                }

                if (added.TryGetValue(pair.Key, out object? existing) && !Equals(existing, pair.Value))
                {
                    throw new ReplInputConflictException($"Hooks add different values for namespace name '{pair.Key}'.");
                }

                added[pair.Key] = pair.Value;
            }
        }

        ResolvedNamespaceEdits edits = new(
            added.OrderBy(static pair => pair.Key, StringComparer.Ordinal)
                .Select(static pair => new NamespaceAddRecord(pair.Key, pair.Value))
                .ToArray(),
            dropped.OrderBy(static pair => pair.Key, StringComparer.Ordinal)
                .Select(static pair => new NamespaceDropRecord(pair.Key, pair.Value))
                .ToArray());
        return new NamespacePlan(
            dropped.Keys.ToArray(),
            allowMissing,
            new ReadOnlyDictionary<string, object?>(added),
            edits);
    }

    private static CodePlan ApplyCodeEffects(string original, IReadOnlyList<HookEffect> effects)
    {
        bool[] deleted = new bool[original.Length];
        List<CodeDeleteRecord> deleteRecords = [];
        foreach (DeleteCodeEffect effect in effects.OfType<DeleteCodeEffect>())
        {
            int start = ResolveOffset(effect.Start, original.Length);
            int end = ResolveOffset(effect.End, original.Length);
            if (start > end)
            {
                throw new CodeEditOffsetException($"Code deletion start {start} is after end {end}.");
            }

            for (int index = start; index < end; index++)
            {
                deleted[index] = true;
            }
        }

        int runStart = -1;
        for (int index = 0; index <= deleted.Length; index++)
        {
            bool removing = index < deleted.Length && deleted[index];
            if (removing && runStart < 0)
            {
                runStart = index;
            }
            else if (!removing && runStart >= 0)
            {
                deleteRecords.Add(new CodeDeleteRecord(runStart, index, original[runStart..index]));
                runStart = -1;
            }
        }

        List<CodeInsertion> insertions = [];
        int order = 0;
        foreach (InsertCodeEffect effect in effects.OfType<InsertCodeEffect>())
        {
            int position = ResolveOffset(effect.Position, original.Length);
            insertions.Add(new CodeInsertion(position, order++, effect.Text));
        }

        List<CodeInsertion> ordered = insertions
            .OrderBy(static insertion => insertion.Position)
            .ThenBy(static insertion => insertion.Order)
            .ToList();
        StringBuilder result = new(original.Length);
        for (int position = 0; position <= original.Length; position++)
        {
            foreach (CodeInsertion insertion in ordered.Where(item => item.Position == position))
            {
                result.Append(insertion.Text);
            }

            if (position < original.Length && !deleted[position])
            {
                result.Append(original[position]);
            }
        }

        ResolvedCodeEdits edits = new(
            ordered.Select(insertion => new CodeInsertRecord(insertion.Text, insertion.Position)).ToArray(),
            deleteRecords);
        return new CodePlan(result.ToString(), edits);
    }

    private static LlmResponse ApplyLlmModifications(
        LlmResponse original,
        IEnumerable<ModifyLlmResponseEffect> modifications)
    {
        LlmResponse result = original;
        foreach (ModifyLlmResponseEffect effect in modifications)
        {
            result = new LlmResponse(
                effect.Content.TryGetValue(out string? content) ? content : result.Content,
                effect.PromptTokens.TryGetValue(out long? promptTokens) ? promptTokens : result.PromptTokens,
                effect.CompletionTokens.TryGetValue(out long? completionTokens) ? completionTokens : result.CompletionTokens,
                effect.CachedTokens.TryGetValue(out long? cachedTokens) ? cachedTokens : result.CachedTokens,
                effect.CostUsd.TryGetValue(out decimal? costUsd) ? costUsd : result.CostUsd,
                effect.Extra.TryGetValue(out IReadOnlyDictionary<string, System.Text.Json.JsonElement>? extra)
                    ? extra
                    : result.Extra,
                effect.RawResponse.TryGetValue(out System.Text.Json.JsonElement? rawResponse)
                    ? rawResponse
                    : result.RawResponse);
        }

        return result;
    }

    private static LlmResponse FoldLlmSupplies(IReadOnlyList<LlmResponse> responses)
    {
        LlmResponse first = responses[0];
        for (int index = 1; index < responses.Count; index++)
        {
            if (!Equivalent(first, responses[index]))
            {
                throw new LlmResponseConflictException("Hooks supplied different LLM responses for one query.");
            }
        }

        return first;
    }

    private static bool Equivalent(LlmResponse left, LlmResponse right) =>
        left.Content == right.Content &&
        left.PromptTokens == right.PromptTokens &&
        left.CompletionTokens == right.CompletionTokens &&
        left.CachedTokens == right.CachedTokens &&
        left.CostUsd == right.CostUsd &&
        Equivalent(left.Extra, right.Extra) &&
        Equivalent(left.RawResponse, right.RawResponse);

    private static bool Equivalent(
        IReadOnlyDictionary<string, System.Text.Json.JsonElement> left,
        IReadOnlyDictionary<string, System.Text.Json.JsonElement> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        foreach (KeyValuePair<string, System.Text.Json.JsonElement> pair in left)
        {
            if (!right.TryGetValue(pair.Key, out System.Text.Json.JsonElement candidate) ||
                pair.Value.ValueKind != candidate.ValueKind ||
                !string.Equals(
                    pair.Value.GetRawText(),
                    candidate.GetRawText(),
                    StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private static bool Equivalent(
        System.Text.Json.JsonElement? left,
        System.Text.Json.JsonElement? right) =>
        left.HasValue == right.HasValue &&
        (!left.HasValue ||
         string.Equals(
             left.Value.GetRawText(),
             right!.Value.GetRawText(),
             StringComparison.Ordinal));

    private static ExecResult FoldExecResults(
        ExecResult? original,
        IReadOnlyList<ExecResult> carried)
    {
        if (carried.Count == 0)
        {
            return original ?? throw new InvalidOperationException("No execution result exists.");
        }

        ExecResult folded = FoldCarriedExecResults(carried);
        if (folded is Continue transformedContinue && original is Continue originalContinue)
        {
            return new Continue(
                string.Join(Environment.NewLine, originalContinue.Output, transformedContinue.Output),
                CombineOptionalExceptions([originalContinue.Exception, transformedContinue.Exception]));
        }

        return folded;
    }

    private static ExecResult FoldCarriedExecResults(IReadOnlyList<ExecResult> carried)
    {
        IReadOnlyList<Raise> raises = carried.OfType<Raise>().ToArray();
        if (raises.Count > 0)
        {
            Exception exception = raises.Count == 1
                ? raises[0].Exception
                : new AggregateException(raises.Select(static result => result.Exception));
            return new Raise(exception);
        }

        IReadOnlyList<Return> returns = carried.OfType<Return>().ToArray();
        if (returns.Count > 0)
        {
            Return first = returns[0];
            if (returns.Skip(1).Any(value => !Equals(first.Value, value.Value)))
            {
                throw new ReturnValueConflictException("Hooks supplied distinct return values.");
            }

            return first;
        }

        IReadOnlyList<Continue> continues = carried.OfType<Continue>().ToArray();
        string output = string.Join(Environment.NewLine, continues.Select(static result => result.Output));
        Exception? exceptionToCarry = CombineOptionalExceptions(continues.Select(static result => result.Exception));
        return new Continue(output, exceptionToCarry);
    }

    private static TerminalExecResult? FoldTerminalSupplies(IReadOnlyList<TerminalExecResult> carried)
    {
        if (carried.Count == 0)
        {
            return null;
        }

        return FoldTerminal(null, carried);
    }

    private static TerminalExecResult FoldTerminalModifications(
        TerminalExecResult original,
        IReadOnlyList<TerminalExecResult> carried) =>
        FoldTerminal(original, carried);

    private static TerminalExecResult FoldTerminal(
        TerminalExecResult? original,
        IReadOnlyList<TerminalExecResult> carried)
    {
        if (carried.Count == 0)
        {
            return original ?? throw new InvalidOperationException("No terminal invoke result exists.");
        }

        IReadOnlyList<Raise> raises = carried.OfType<Raise>().ToArray();
        if (raises.Count > 0)
        {
            return new Raise(raises.Count == 1
                ? raises[0].Exception
                : new AggregateException(raises.Select(static result => result.Exception)));
        }

        Return first = carried.OfType<Return>().First();
        if (carried.OfType<Return>().Skip(1).Any(value => !Equals(first.Value, value.Value)))
        {
            throw new ReturnValueConflictException("Hooks supplied distinct terminal invoke values.");
        }

        return first;
    }

    private static Exception? CombineOptionalExceptions(IEnumerable<Exception?> exceptions)
    {
        Exception[] present = exceptions.Where(static exception => exception is not null).Select(static exception => exception!)
            .ToArray();
        return present.Length switch
        {
            0 => null,
            1 => present[0],
            _ => new AggregateException(present)
        };
    }

    private static JazMessage Stamp(
        JazMessage message,
        string invokeId,
        int iteration,
        int? stepId,
        MessageProvenance provenance) =>
        message with
        {
            Provenance = provenance,
            Sidecar = new MessageSidecar(
                invokeId,
                iteration >= 0 ? iteration : null,
                stepId)
        };

    private static void ReplaceMessages(
        JazThread? thread,
        List<JazMessage> messages,
        IReadOnlyList<JazMessage> replacement)
    {
        messages.Clear();
        messages.AddRange(replacement);
        thread?.ReplaceMessages(replacement);
    }

    private static int ResolveIndex(int? coordinate, int count, bool append)
    {
        int raw = coordinate ?? (append ? count : -1);
        if (raw == int.MaxValue && append)
        {
            return count;
        }

        int result = raw < 0 ? count + raw : raw;
        if (result < 0 || result > count || (!append && result == count))
        {
            throw new MessageEditIndexException($"Message coordinate {raw} is outside the current snapshot.");
        }

        return result;
    }

    private static int ResolveOffset(int coordinate, int length)
    {
        if (coordinate == int.MaxValue)
        {
            return length;
        }

        int result = coordinate < 0 ? length + coordinate : coordinate;
        if (result < 0 || result > length)
        {
            throw new CodeEditOffsetException($"Code offset {coordinate} is outside the source.");
        }

        return result;
    }

    private static IReadOnlyDictionary<string, object?> Snapshot(
        IReadOnlyDictionary<string, object?> values) =>
        new ReadOnlyDictionary<string, object?>(
            new Dictionary<string, object?>(values, StringComparer.Ordinal));

    private sealed record QueryResult(
        LlmResponse Response,
        IReadOnlyList<JazMessage> PersistentMessages,
        ResolvedMessageEdits Edits);

    private sealed record InputPlan(
        IReadOnlyDictionary<string, object?> Inputs,
        ResolvedInputEdits Edits);

    private sealed record MessagePlan(
        IReadOnlyList<JazMessage> Shown,
        IReadOnlyList<JazMessage> Persistent,
        ResolvedMessageEdits Edits);

    private sealed record NamespacePlan(
        IReadOnlyList<string> DroppedNames,
        IReadOnlySet<string> AllowMissing,
        IReadOnlyDictionary<string, object?> Additions,
        ResolvedNamespaceEdits Edits);

    private sealed record CodePlan(string Code, ResolvedCodeEdits Edits);

    private sealed record MessageInsertion(
        int Position,
        int Order,
        bool Persistent,
        IReadOnlyList<JazMessage> Messages);

    private sealed record CodeInsertion(int Position, int Order, string Text);
}
