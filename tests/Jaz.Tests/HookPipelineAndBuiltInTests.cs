using System.Text.Json;
using Xunit;

namespace Jaz.Tests;

public sealed class HookPipelineAndBuiltInTests
{
    public static TheoryData<string, string> ValidStageEffects => new()
    {
        { "invoke-enter", "abort" },
        { "invoke-enter", "add-inputs" },
        { "invoke-enter", "drop-inputs" },
        { "invoke-enter", "disable-recursion" },
        { "invoke-enter", "withhold-history" },
        { "invoke-send", "abort" },
        { "invoke-send", "supply-invoke" },
        { "invoke-complete", "abort" },
        { "invoke-complete", "modify-invoke" },
        { "llm-enter", "abort" },
        { "llm-enter", "add-messages" },
        { "llm-enter", "drop-messages" },
        { "llm-send", "abort" },
        { "llm-send", "supply-llm" },
        { "llm-complete", "abort" },
        { "llm-complete", "modify-llm" },
        { "llm-exit", "abort" },
        { "repl-enter", "abort" },
        { "repl-enter", "add-namespace" },
        { "repl-enter", "drop-namespace" },
        { "repl-enter", "insert-code" },
        { "repl-enter", "delete-code" },
        { "repl-send", "abort" },
        { "repl-send", "supply-exec" },
        { "repl-complete", "abort" },
        { "repl-complete", "modify-exec" },
        { "repl-exit", "abort" }
    };

    [Theory]
    [MemberData(nameof(ValidStageEffects))]
    public void Dispatcher_accepts_every_declared_stage_effect(string stage, string effectId)
    {
        HookEffect effect = Effect(effectId);
        HookDispatcher dispatcher = Dispatcher(new ObservingHook(_ => [effect]));

        HookDispatchResult<HookEvent> emitted = Emit(dispatcher, Event(stage));

        Assert.Same(effect, Assert.Single(emitted.Effects));
    }

    [Theory]
    [InlineData("invoke-enter")]
    [InlineData("invoke-send")]
    [InlineData("invoke-complete")]
    [InlineData("invoke-exit")]
    [InlineData("llm-enter")]
    [InlineData("llm-send")]
    [InlineData("llm-complete")]
    [InlineData("llm-retry")]
    [InlineData("llm-exit")]
    [InlineData("repl-enter")]
    [InlineData("repl-send")]
    [InlineData("repl-complete")]
    [InlineData("repl-exit")]
    public void Dispatcher_rejects_an_effect_outside_its_stage(string stage)
    {
        HookEffect invalid = stage == "invoke-enter"
            ? Effect("supply-llm")
            : Effect("add-inputs");
        HookDispatcher dispatcher = Dispatcher(new ObservingHook(_ => [invalid]));

        InvalidEffectException exception = Assert.Throws<InvalidEffectException>(
            () => Emit(dispatcher, Event(stage)));

        Assert.Contains(invalid.GetType().Name, exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("invoke-enter")]
    [InlineData("invoke-send")]
    [InlineData("invoke-complete")]
    [InlineData("invoke-exit")]
    [InlineData("llm-enter")]
    [InlineData("llm-send")]
    [InlineData("llm-complete")]
    [InlineData("llm-retry")]
    [InlineData("llm-exit")]
    [InlineData("repl-enter")]
    [InlineData("repl-send")]
    [InlineData("repl-complete")]
    [InlineData("repl-exit")]
    public void BlackboardWrite_is_valid_at_every_stage_and_visible_next_generation(string stage)
    {
        ObservingHook writer = new(_ => [new BlackboardWriteEffect("key", stage)]);
        HookEvent? first = null;
        ObservingHook reader = new(@event =>
        {
            first ??= @event;
            return [];
        });
        HookDispatcher dispatcher = Dispatcher(writer, reader);

        Emit(dispatcher, Event(stage));
        Emit(dispatcher, new InvokeExit { Outcome = new Completed<TerminalExecResult>(new Return(1)) });

        Assert.Empty(first!.Blackboard);
        Assert.Equal(stage, dispatcher.Blackboard["key"]);
    }

    [Fact]
    public async Task Abort_precedes_other_effects_and_multiple_aborts_are_aggregated()
    {
        InvalidOperationException first = new("first");
        ArgumentException second = new("second");
        ObservingHook left = new(@event => @event is InvokeEnter
            ?
            [
                new AddInputsEffect(new Dictionary<string, object?> { ["ignored"] = true }),
                new AbortEffect(first)
            ]
            : []);
        ObservingHook right = new(@event => @event is InvokeEnter
            ? [new AbortEffect(second)]
            : []);
        Jaz.Configure(TestValues.Config());

        AggregateException error = await Assert.ThrowsAsync<AggregateException>(
            () => Jaz.InvokeAsync(new InvokeRequest(), left, right).AsTask());

        Assert.Equal([first, second], error.Flatten().InnerExceptions);
        Assert.DoesNotContain(left.Events.OfType<InvokeSend>(), _ => true);
    }

    [Fact]
    public void Blackboard_seed_conflict_fails_before_any_event()
    {
        ReservingHook left = new(
            seed: new Dictionary<string, object?> { ["shared"] = 1 });
        ReservingHook right = new(
            seed: new Dictionary<string, object?> { ["shared"] = 2 });

        BlackboardSeedConflictException error = Assert.Throws<BlackboardSeedConflictException>(
            () => Dispatcher(left, right));

        Assert.Contains("shared", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Runtime_blackboard_write_conflict_fails_after_all_hooks_observe()
    {
        int observations = 0;
        HookDispatcher dispatcher = Dispatcher(
            new ObservingHook(@event =>
            {
                observations++;
                return [new BlackboardWriteEffect("shared", 1)];
            }),
            new ObservingHook(@event =>
            {
                observations++;
                return [new BlackboardWriteEffect("shared", 2)];
            }));

        Assert.Throws<BlackboardWriteConflictException>(
            () => Emit(dispatcher, Event("invoke-enter")));

        Assert.Equal(2, observations);
        Assert.Empty(dispatcher.Blackboard);
    }

    [Fact]
    public void Caller_metadata_overlays_hook_seed_for_the_same_key()
    {
        ReservingHook hook = new(
            seed: new Dictionary<string, object?> { ["owner"] = "hook" });
        HookDispatcher dispatcher = new(
            TestValues.Config(),
            "invoke",
            1,
            new Dictionary<string, object?>(),
            [hook],
            new Dictionary<string, object?> { ["owner"] = "caller" });

        Assert.Equal("caller", dispatcher.Blackboard["owner"]);
    }

    [Theory]
    [InlineData("input")]
    [InlineData("namespace")]
    [InlineData("llm-field")]
    [InlineData("blackboard")]
    [InlineData("llm-supply")]
    [InlineData("exec-return")]
    [InlineData("invoke-return")]
    public void Sole_authority_reservations_reject_second_claim(string reservation)
    {
        ReservingHook left = Reservation(reservation);
        ReservingHook right = Reservation(reservation);

        HookActivationException error = Assert.Throws<HookActivationException>(
            () => Dispatcher(left, right));

        Assert.Contains("More than one hook", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, 7, 2)]
    [InlineData(1, 7, 1)]
    public async Task ReturnType_recovers_or_caps_rejected_returns(
        int? maxFailures,
        int finalValue,
        int callCount)
    {
        LlmResponse[] responses = maxFailures is null
            ?
            [
                new LlmResponse("return \"bad\";"),
                new LlmResponse($"return {finalValue};")
            ]
            :
            [
                new LlmResponse("return \"bad\";"),
                new LlmResponse("return \"still bad\";")
            ];
        MockLlm llm = new(responses);
        Jaz.Configure(TestValues.Config(llm, CreateRepl()));
        ReturnType<int> hook = new(maxFailures: maxFailures);

        if (maxFailures is null)
        {
            Assert.Equal(finalValue, await Jaz.InvokeAsync(hook, new InvokeRequest()));
            Assert.Equal(callCount, llm.CallCount);
        }
        else
        {
            ReturnTypeException error = await Assert.ThrowsAsync<ReturnTypeException>(
                () => Jaz.InvokeAsync(hook, new InvokeRequest()).AsTask());
            Assert.Contains("Expected", error.Message, StringComparison.Ordinal);
            Assert.Equal(callCount, llm.CallCount);
        }
    }

    [Fact]
    public async Task ReturnType_terminal_backstop_rejects_supplied_wrong_type()
    {
        Jaz.Configure(TestValues.Config());
        ObservingHook supplier = new(@event => @event is InvokeSend
            ? [new SupplyInvokeResultEffect(new Return("bad"))]
            : []);

        ReturnTypeException error = await Assert.ThrowsAsync<ReturnTypeException>(
            () => Jaz.InvokeAsync(new ReturnType<int>(), new InvokeRequest(), supplier).AsTask());

        Assert.Contains("int", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(2, false)]
    public async Task ValidateReturn_recovers_and_honors_failure_cap(
        int? maxFailures,
        bool succeeds)
    {
        MockLlm llm = new(
        [
            new LlmResponse("return -1;"),
            new LlmResponse(maxFailures is null ? "return 5;" : "return -2;")
        ]);
        Jaz.Configure(TestValues.Config(llm, CreateRepl()));
        ValidateReturn<int> hook = new(
            value => value > 0 ? null : "must be positive",
            maxFailures: maxFailures);

        if (succeeds)
        {
            Assert.Equal(5, await Jaz.InvokeAsync(new InvokeRequest(), hook));
        }
        else
        {
            JazException error = await Assert.ThrowsAnyAsync<JazException>(
                () => Jaz.InvokeAsync(new InvokeRequest(), hook).AsTask());
            Assert.Equal("must be positive", error.Message);
        }

        Assert.Equal(2, llm.CallCount);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(1, false)]
    public async Task ValidateReplCode_vetoes_rejected_code_and_honors_cap(
        int? maxFailures,
        bool recovers)
    {
        MockLlm llm = new(
        [
            new LlmResponse("forbidden"),
            new LlmResponse("return 3;")
        ]);
        ProbeRepl repl = new(new Return(3));
        Jaz.Configure(TestValues.Config(llm, repl));
        ValidateReplCode hook = new(
            code => code.Contains("forbidden", StringComparison.Ordinal)
                ? "forbidden code"
                : null,
            maxFailures);

        if (recovers)
        {
            Assert.Equal(3, await Jaz.InvokeAsync(new InvokeRequest(), hook));
            Assert.Equal(["return 3;"], repl.ExecutedCode);
        }
        else
        {
            JazException error = await Assert.ThrowsAnyAsync<JazException>(
                () => Jaz.InvokeAsync(new InvokeRequest(), hook).AsTask());
            Assert.Equal("forbidden code", error.Message);
            Assert.Empty(repl.ExecutedCode);
        }
    }

    [Fact]
    public async Task BudgetPool_call_cap_is_concurrency_safe()
    {
        TaskCompletionSource firstCall = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        MockLlm llm = new(async (_, token) =>
        {
            firstCall.TrySetResult();
            await release.Task.WaitAsync(token);
            return new LlmResponse("return 1;", costUsd: 0m);
        });
        Jaz.Configure(TestValues.Config(llm, new ProbeRepl(new Return(1))));
        BudgetPool pool = new(maximumCalls: 1);
        using IDisposable activated = pool.Activate();

        Task<object?> first = Jaz.InvokeAsync(new InvokeRequest()).AsTask();
        await firstCall.Task;
        await Assert.ThrowsAsync<BudgetPoolExhaustedException>(
            () => Jaz.InvokeAsync(new InvokeRequest()).AsTask());
        release.TrySetResult();
        Assert.Equal(1, await first);

        Assert.Equal(1, pool.CompletedCalls);
        Assert.Equal(1, llm.CallCount);
    }

    [Fact]
    public async Task BudgetPool_cost_accounting_has_no_lost_update_under_concurrency()
    {
        TaskCompletionSource bothCalls = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        int entered = 0;
        MockLlm llm = new(async (_, token) =>
        {
            if (Interlocked.Increment(ref entered) == 2)
            {
                bothCalls.TrySetResult();
            }

            await bothCalls.Task.WaitAsync(token);
            return new LlmResponse("return 1;", costUsd: 0.4m);
        });
        Jaz.Configure(TestValues.Config(llm, new ProbeRepl(new Return(1), new Return(1))));
        BudgetPool pool = new(maximumCostUsd: 0.5m);
        using IDisposable activated = pool.Activate();

        Task<object?>[] tasks =
        [
            Jaz.InvokeAsync(new InvokeRequest()).AsTask(),
            Jaz.InvokeAsync(new InvokeRequest()).AsTask()
        ];
        object?[] values = await Task.WhenAll(tasks.Select(async task =>
        {
            try
            {
                return await task;
            }
            catch (BudgetPoolExhaustedException)
            {
                return null;
            }
        }));
        Assert.Contains(null, values);
        Assert.Equal(0.8m, pool.CostUsd);
        Assert.Equal(2, pool.CompletedCalls);
    }

    [Fact]
    public async Task BudgetPool_aborts_when_required_cost_is_unknown()
    {
        Jaz.Configure(TestValues.Config(
            new MockLlm([new LlmResponse("return 1;", costUsd: null)]),
            new ProbeRepl(new Return(1))));
        BudgetPool pool = new(maximumCostUsd: 1m);

        ModelPricingUnavailableException error =
            await Assert.ThrowsAsync<ModelPricingUnavailableException>(
                () => Jaz.InvokeAsync(new InvokeRequest(), pool).AsTask());

        Assert.Contains("did not report", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task IterationLimit_stops_and_adds_absolute_warning_headroom()
    {
        MockLlm llm = new(
        [
            new LlmResponse("one"),
            new LlmResponse("two"),
            new LlmResponse("three")
        ]);
        Jaz.Configure(TestValues.Config(
            llm,
            new ProbeRepl(new Continue("one"), new Continue("two"), new Continue("three"))));
        IterationLimit limit = new(2, warningHeadroom: 2, warningText: "last turns");
        ObservingHook observer = new();

        await Assert.ThrowsAsync<IterationLimitExhaustedException>(
            () => Jaz.InvokeAsync(new InvokeRequest(), limit, observer).AsTask());

        Assert.Equal(2, llm.CallCount);
        LlmQuerySend[] sends = observer.Events.OfType<LlmQuerySend>().ToArray();
        Assert.All(sends, send => Assert.Contains(
            send.Messages,
            message => message.Content == "last turns"));
    }

    [Fact]
    public async Task RecursionLimit_disables_subinvoke_at_leaf()
    {
        ProbeRepl repl = new(
            async (root, _) =>
            {
                object? child = await root.Initialization.Subinvoke!.InvokeAsync(
                    new Dictionary<string, object?>());
                return new Return(child);
            },
            (_, _) => new ValueTask<ExecResult>(new Return("leaf")));
        Jaz.Configure(TestValues.Config(new MockLlm("root"), repl));
        RecursionLimit limit = new(2);
        ObservingHook observer = new();
        using IDisposable activation = limit.Activate();
        using IDisposable observerActivation = observer.Activate();

        Assert.Equal("leaf", await Jaz.InvokeAsync(new InvokeRequest()));

        InvokeEnter child = observer.Events.OfType<InvokeEnter>()
            .Single(static @event => @event.Depth == 2);
        InvokeSend leaf = observer.Events.OfType<InvokeSend>()
            .Single(@event => @event.InvokeId == child.InvokeId);
        Assert.True(leaf.RecursionDisabled);
    }

    [Fact]
    public void RecursionLimit_aborts_depth_beyond_cap()
    {
        HookDispatcher dispatcher = new(
            TestValues.Config(),
            "deep",
            depth: 3,
            new Dictionary<string, object?>(),
            [new RecursionLimit(2)]);

        HookDispatchResult<InvokeEnter> emitted = dispatcher.Emit(new InvokeEnter());

        AbortEffect abort = Assert.Single(emitted.Effects.OfType<AbortEffect>());
        Assert.IsType<RecursionLimitException>(abort.Exception);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BudgetForcing_defers_the_first_terminal_result(bool raises)
    {
        ExecResult terminal = raises
            ? new Raise(new InvalidOperationException("early"))
            : new Return("early");
        ProbeRepl repl = new(terminal, new Return("final"));
        MockLlm llm = new(
        [
            new LlmResponse("early"),
            new LlmResponse("final")
        ]);
        Jaz.Configure(TestValues.Config(llm, repl));

        object? result = await Jaz.InvokeAsync(
            new InvokeRequest(),
            new BudgetForcing(1, "keep working"));

        Assert.Equal("final", result);
        Assert.Equal(2, llm.CallCount);
    }

    [Fact]
    public async Task ContextWindowWarning_uses_previous_prompt_usage()
    {
        MockLlm llm = new(
        [
            new LlmResponse("first", promptTokens: 90),
            new LlmResponse("second", promptTokens: 95)
        ],
        new ModelInfo("window", MaxInputTokens: 100));
        Jaz.Configure(TestValues.Config(
            llm,
            new ProbeRepl(new Continue("next"), new Return("done"))));
        ObservingHook observer = new();

        Assert.Equal(
            "done",
            await Jaz.InvokeAsync(
                new InvokeRequest(),
                new ContextWindowWarning(20, "near limit"),
                observer));

        LlmQuerySend second = observer.Events.OfType<LlmQuerySend>()
            .Single(static @event => @event.Iteration == 1);
        Assert.Contains(
            second.Messages,
            message => message.Content == "near limit");
    }

    [Fact]
    public async Task FileLogger_records_every_event_in_order()
    {
        using TestDirectory directory = TestDirectory.Create();
        string path = directory.File("events.log");
        Jaz.Configure(TestValues.Config(
            new MockLlm("return 1;"),
            new ProbeRepl(new Return(1))));

        await Jaz.InvokeAsync(new InvokeRequest(), new FileLogger(path));

        string[] lines = File.ReadAllLines(path);
        Assert.True(lines.Length >= 8);
        Assert.Contains("InvokeEnter", lines[0], StringComparison.Ordinal);
        Assert.Contains("InvokeExit", lines[^1], StringComparison.Ordinal);
        Assert.True(lines.Select(static line =>
                line.Split(' ', StringSplitOptions.RemoveEmptyEntries)[3])
            .SequenceEqual(
            [
                "InvokeEnter",
                "InvokeSend",
                "LlmQueryEnter",
                "LlmQuerySend",
                "LlmQueryComplete",
                "LlmQueryExit",
                "ReplExecEnter",
                "ReplExecSend",
                "ReplExecComplete",
                "ReplExecExit",
                "InvokeComplete",
                "InvokeExit"
            ]));
    }

    [Fact]
    public async Task TrajectoryRecorder_can_supply_equivalent_replay_responses()
    {
        LlmResponse[] source =
        [
            new LlmResponse("continue", 2, 3, 1, 0.1m),
            new LlmResponse("finish", 4, 5, 2, 0.2m)
        ];
        Jaz.Configure(TestValues.Config(
            new MockLlm(source),
            new ProbeRepl(new Continue("observe"), new Return("done"))));
        TrajectoryRecorder recorder = new();

        Assert.Equal("done", await Jaz.InvokeAsync(new InvokeRequest(), recorder));
        JsonElement trajectory = Assert.Single(recorder.GetTrajectories());
        JsonElement[] replaySteps = trajectory.GetProperty("steps")
            .EnumerateArray()
            .Where(static step => step.GetProperty("llm_call_count").GetInt32() == 1)
            .ToArray();
        LlmResponse[] responses = replaySteps
            .Select(static step => new LlmResponse(step.GetProperty("message").GetString()))
            .ToArray();
        Assert.Equal(["continue", "finish"], responses.Select(static response => response.Content));

        Jaz.Configure(TestValues.Config(
            new MockLlm("must not be called"),
            new ProbeRepl(new Continue("observe"), new Return("done"))));
        TrajectoryReplay replay = new(responses);
        Assert.Equal("done", await Jaz.InvokeAsync(new InvokeRequest(), replay));
        Assert.Equal(0, replay.Remaining);
    }

    [Fact]
    public async Task TrajectoryReplay_reports_response_order_divergence()
    {
        Jaz.Configure(TestValues.Config(
            new MockLlm("unused"),
            new ProbeRepl(new Continue("observe"), new Return("done"))));
        TrajectoryReplay replay = new([new LlmResponse("only one")]);

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Jaz.InvokeAsync(new InvokeRequest(), replay).AsTask());

        Assert.Contains("exhausted", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MetadataHook_seeds_observable_blackboard_data()
    {
        Jaz.Configure(TestValues.Config(
            new MockLlm("return 1;"),
            new ProbeRepl(new Return(1))));
        MetadataHook metadata = new(
            new Dictionary<string, object?> { ["owner"] = "hook" });
        ObservingHook observer = new();

        await Jaz.InvokeAsync(
            new InvokeRequest(
                metadata: new Dictionary<string, object?> { ["owner"] = "caller" }),
            metadata,
            observer);

        InvokeEnter entered = Assert.Single(observer.Events.OfType<InvokeEnter>());
        Assert.Equal("caller", entered.Blackboard["owner"]);
    }

    private static CSharpRepl CreateRepl() =>
        new(new CSharpReplOptions { RejectFinishOnPrintedOutput = false });

    private static HookDispatcher Dispatcher(params Hook[] hooks) =>
        new(
            TestValues.Config(),
            "invoke",
            1,
            new Dictionary<string, object?>(),
            hooks);

    private static ReservingHook Reservation(string reservation) =>
        reservation switch
        {
            "input" => new ReservingHook(inputs: new HashSet<string>(["x"])),
            "namespace" => new ReservingHook(@namespace: new HashSet<string>(["x"])),
            "llm-field" => new ReservingHook(llmFields: new HashSet<string>(["Content"])),
            "blackboard" => new ReservingHook(blackboard: new HashSet<string>(["x"])),
            "llm-supply" => new ReservingHook(reservesLlm: true),
            "exec-return" => new ReservingHook(reservesExec: true),
            "invoke-return" => new ReservingHook(reservesInvoke: true),
            _ => throw new ArgumentOutOfRangeException(nameof(reservation))
        };

    private static HookEvent Event(string stage) =>
        stage switch
        {
            "invoke-enter" => new InvokeEnter(),
            "invoke-send" => new InvokeSend(),
            "invoke-complete" => new InvokeComplete { Result = new Return(1) },
            "invoke-exit" => new InvokeExit
            {
                Outcome = new Completed<TerminalExecResult>(new Return(1))
            },
            "llm-enter" => new LlmQueryEnter(),
            "llm-send" => new LlmQuerySend(),
            "llm-complete" => new LlmQueryComplete { Response = new LlmResponse("code") },
            "llm-retry" => new LlmQueryRetry
            {
                Exception = new Exception("retry")
            },
            "llm-exit" => new LlmQueryExit
            {
                Outcome = new Completed<LlmResponse>(new LlmResponse("code"))
            },
            "repl-enter" => new ReplExecEnter(),
            "repl-send" => new ReplExecSend(),
            "repl-complete" => new ReplExecComplete { ExecResult = new Continue("next") },
            "repl-exit" => new ReplExecExit
            {
                Outcome = new Completed<ExecResult>(new Continue("next"))
            },
            _ => throw new ArgumentOutOfRangeException(nameof(stage))
        };

    private static HookEffect Effect(string effect) =>
        effect switch
        {
            "abort" => new AbortEffect(new InvalidOperationException("abort")),
            "add-inputs" => new AddInputsEffect(
                new Dictionary<string, object?> { ["x"] = 1 }),
            "drop-inputs" => new DropInputsEffect(["x"], ["x"]),
            "disable-recursion" => new DisableRecursionEffect(),
            "withhold-history" => new WithholdReplHistoryEffect(),
            "supply-invoke" => new SupplyInvokeResultEffect(new Return(1)),
            "modify-invoke" => new ModifyInvokeResultEffect(new Return(1)),
            "add-messages" => new AddMessagesEffect([new JazMessage(MessageRole.User, "x")]),
            "drop-messages" => new DropMessagesEffect([0], persistent: true),
            "supply-llm" => new SupplyLlmResponseEffect(new LlmResponse("code")),
            "modify-llm" => new ModifyLlmResponseEffect
            {
                Content = Optional<string?>.Of("changed")
            },
            "add-namespace" => new AddToNamespaceEffect(
                new Dictionary<string, object?> { ["x"] = 1 }),
            "drop-namespace" => new DropFromNamespaceEffect(["x"], ["x"]),
            "insert-code" => new InsertCodeEffect("x"),
            "delete-code" => new DeleteCodeEffect(0, 0),
            "supply-exec" => new SupplyExecResultEffect(new Return(1)),
            "modify-exec" => new ModifyExecResultEffect(new Return(1)),
            _ => throw new ArgumentOutOfRangeException(nameof(effect))
        };

    private static HookDispatchResult<HookEvent> Emit(
        HookDispatcher dispatcher,
        HookEvent @event) =>
        @event switch
        {
            InvokeEnter value => Upcast(dispatcher.Emit(value)),
            InvokeSend value => Upcast(dispatcher.Emit(value)),
            InvokeComplete value => Upcast(dispatcher.Emit(value)),
            InvokeExit value => Upcast(dispatcher.Emit(value)),
            LlmQueryEnter value => Upcast(dispatcher.Emit(value)),
            LlmQuerySend value => Upcast(dispatcher.Emit(value)),
            LlmQueryComplete value => Upcast(dispatcher.Emit(value)),
            LlmQueryRetry value => Upcast(dispatcher.Emit(value)),
            LlmQueryExit value => Upcast(dispatcher.Emit(value)),
            ReplExecEnter value => Upcast(dispatcher.Emit(value)),
            ReplExecSend value => Upcast(dispatcher.Emit(value)),
            ReplExecComplete value => Upcast(dispatcher.Emit(value)),
            ReplExecExit value => Upcast(dispatcher.Emit(value)),
            _ => throw new ArgumentOutOfRangeException(nameof(@event))
        };

    private static HookDispatchResult<HookEvent> Upcast<T>(HookDispatchResult<T> result)
        where T : HookEvent =>
        new(result.Event, result.Effects);

    private sealed class ReservingHook : Hook
    {
        public ReservingHook(
            IReadOnlyDictionary<string, object?>? seed = null,
            IReadOnlySet<string>? inputs = null,
            IReadOnlySet<string>? @namespace = null,
            IReadOnlySet<string>? llmFields = null,
            IReadOnlySet<string>? blackboard = null,
            bool reservesLlm = false,
            bool reservesExec = false,
            bool reservesInvoke = false)
        {
            BlackboardSeed = seed ??
                new Dictionary<string, object?>(StringComparer.Ordinal);
            ReservedInputNames = inputs ??
                new HashSet<string>(StringComparer.Ordinal);
            ReservedNamespaceNames = @namespace ??
                new HashSet<string>(StringComparer.Ordinal);
            ReservedLlmResponseFields = llmFields ??
                new HashSet<string>(StringComparer.Ordinal);
            ReservedBlackboardKeys = blackboard ??
                new HashSet<string>(StringComparer.Ordinal);
            ReservesLlmResponse = reservesLlm;
            ReservesExecReturn = reservesExec;
            ReservesInvokeReturn = reservesInvoke;
        }

        public override IReadOnlyDictionary<string, object?> BlackboardSeed { get; }
        public override IReadOnlySet<string> ReservedInputNames { get; }
        public override IReadOnlySet<string> ReservedNamespaceNames { get; }
        public override IReadOnlySet<string> ReservedLlmResponseFields { get; }
        public override IReadOnlySet<string> ReservedBlackboardKeys { get; }
        public override bool ReservesLlmResponse { get; }
        public override bool ReservesExecReturn { get; }
        public override bool ReservesInvokeReturn { get; }
    }
}
