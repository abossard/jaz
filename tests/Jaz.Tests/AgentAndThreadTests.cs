using Xunit;

namespace Jaz.Tests;

public sealed class AgentAndThreadTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Repl_results_emit_the_expected_exit_outcome(int caseId)
    {
        ExecResult result = caseId switch
        {
            0 => new Continue("observe"),
            1 => new Return(42),
            _ => new Raise(new InvalidOperationException("raised"))
        };
        ProbeRepl repl = caseId == 0
            ? new ProbeRepl(result, new Return("finished"))
            : new ProbeRepl(result);
        Jaz.Configure(TestValues.Config(new MockLlm(
            [new LlmResponse("step 1"), new LlmResponse("step 2")]), repl));
        ObservingHook observer = new();

        if (caseId == 2)
        {
            InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(
                () => Jaz.InvokeAsync(new InvokeRequest(), observer).AsTask());
            Assert.Equal("raised", error.Message);
        }
        else
        {
            object? value = await Jaz.InvokeAsync(new InvokeRequest(), observer);
            Assert.Equal(caseId == 0 ? "finished" : 42, value);
        }

        ReplExecExit exit = Assert.Single(
            observer.Events.OfType<ReplExecExit>(),
            static item => item.Iteration == 0);
        Completed<ExecResult> completed =
            Assert.IsType<Completed<ExecResult>>(exit.Outcome);
        Assert.IsType(result.GetType(), completed.Result);

        if (caseId == 0)
        {
            Continue continuation = Assert.IsType<Continue>(completed.Result);
            Assert.Equal("observe", continuation.Output);
        }
    }

    [Fact]
    public async Task AgentLoop_uses_zero_based_iteration_numbers()
    {
        ProbeRepl repl = new(
            new Continue("one"),
            new Continue("two"),
            new Return("done"));
        Jaz.Configure(TestValues.Config(
            new MockLlm(
            [
                new LlmResponse("code 0"),
                new LlmResponse("code 1"),
                new LlmResponse("code 2")
            ]),
            repl));
        ObservingHook observer = new();

        object? result = await Jaz.InvokeAsync(new InvokeRequest(), observer);

        Assert.Equal("done", result);
        Assert.Equal(
            [0, 1, 2],
            observer.Events.OfType<LlmQueryEnter>()
                .Select(static @event => @event.Iteration));
        Assert.Equal(
            [0, 1, 2],
            observer.Events.OfType<ReplExecEnter>()
                .Select(static @event => @event.Iteration));
    }

    [Fact]
    public async Task Message_edits_distinguish_persistent_and_transient_additions()
    {
        JazMessage persistent = new(MessageRole.User, "persistent", MessageProvenance.Hook);
        JazMessage transient = new(MessageRole.User, "transient", MessageProvenance.Hook);
        ProbeRepl repl = new(new Continue("next"), new Return("done"));
        Jaz.Configure(TestValues.Config(
            new MockLlm(
            [
                new LlmResponse("first"),
                new LlmResponse("second")
            ]),
            repl));
        ObservingHook hook = new(@event => @event is LlmQueryEnter { Iteration: 0 }
            ?
            [
                new AddMessagesEffect([persistent], persistent: true),
                new AddMessagesEffect([transient])
            ]
            : []);

        await Jaz.InvokeAsync(new InvokeRequest(), hook);

        LlmQuerySend[] sends = hook.Events.OfType<LlmQuerySend>().ToArray();
        Assert.Equal(2, sends.Length);
        Assert.Contains(
            sends[0].Messages,
            message => ReferenceEquals(message, persistent));
        Assert.Contains(
            sends[0].Messages,
            message => ReferenceEquals(message, transient));
        Assert.Contains(
            sends[1].Messages,
            message => message.Content == "persistent");
        Assert.DoesNotContain(
            sends[1].Messages,
            message => message.Content == "transient");
    }

    [Fact]
    public async Task Supplied_invoke_result_skips_prompt_REPL_and_LLM()
    {
        MockLlm llm = new("unused");
        ProbeRepl repl = new(new Return("repl"));
        Jaz.Configure(TestValues.Config(llm, repl));
        ObservingHook hook = new(@event => @event is InvokeSend
            ? [new SupplyInvokeResultEffect(new Return("supplied"))]
            : []);

        object? result = await Jaz.InvokeAsync(new InvokeRequest(), hook);

        Assert.Equal("supplied", result);
        Assert.Equal(0, llm.CallCount);
        Assert.Empty(repl.States);
        Assert.DoesNotContain(hook.Events, static @event => @event is LlmQueryEnter);
    }

    [Fact]
    public async Task Supplied_LLM_and_exec_results_bypass_both_real_operations()
    {
        MockLlm llm = new("unused");
        ProbeRepl repl = new(new Return("unused"));
        Jaz.Configure(TestValues.Config(llm, repl));
        ObservingHook hook = new(@event => @event switch
        {
            LlmQuerySend => [new SupplyLlmResponseEffect(new LlmResponse("supplied code"))],
            ReplExecSend => [new SupplyExecResultEffect(new Return("supplied exec"))],
            _ => []
        });

        object? result = await Jaz.InvokeAsync(new InvokeRequest(), hook);

        Assert.Equal("supplied exec", result);
        Assert.Equal(0, llm.CallCount);
        Assert.Empty(repl.ExecutedCode);
        ReplExecSend sent = Assert.Single(hook.Events.OfType<ReplExecSend>());
        Assert.Equal("supplied code", sent.Code);
    }

    [Fact]
    public async Task JazThread_continuation_retains_REPL_state_variables_and_messages()
    {
        CSharpRepl repl = new(new CSharpReplOptions
        {
            RejectFinishOnPrintedOutput = false
        });
        MockLlm llm = new([
            new LlmResponse("var retained = 4; return retained;"),
            new LlmResponse("retained += 3; return retained;")
        ]);
        Jaz.Configure(TestValues.Config(llm, repl));
        JazThread thread = new();

        object? first = await Jaz.InvokeAsync(new InvokeRequest(thread: thread));
        object? state = thread.State;
        object? second = await Jaz.InvokeAsync(new InvokeRequest(thread: thread));

        Assert.Equal(4, first);
        Assert.Equal(7, second);
        Assert.Same(state, thread.State);
        Assert.Equal(2, thread.Steps);
        Assert.Equal(5, thread.Messages.Count);
        Assert.Contains(
            thread.Messages,
            static message => message.Role == MessageRole.Assistant
                && message.Content == "retained += 3; return retained;");
    }

    [Fact]
    public async Task Retained_thread_uses_new_LLM_without_reinitializing_REPL()
    {
        MockLlm first = new("var retained = 5; return retained;");
        MockLlm second = new("return retained + 1;");
        CSharpRepl repl = new(new CSharpReplOptions
        {
            RejectFinishOnPrintedOutput = false
        });
        Jaz.Configure(TestValues.Config(first, repl));
        JazThread thread = new();

        Assert.Equal(5, await Jaz.InvokeAsync(new InvokeRequest(thread: thread)));
        object? state = thread.State;
        Jaz.Configure(llm: second);
        Assert.Equal(6, await Jaz.InvokeAsync(new InvokeRequest(thread: thread)));

        Assert.Equal(1, first.CallCount);
        Assert.Equal(1, second.CallCount);
        Assert.Same(state, thread.State);
    }

    [Fact]
    public async Task JazThread_rejects_concurrent_use()
    {
        TaskCompletionSource entered = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        ProbeRepl repl = new(
            async (_, _) =>
            {
                entered.SetResult();
                await release.Task;
                return new Return("first");
            },
            (_, _) => new ValueTask<ExecResult>(new Return("second")));
        Jaz.Configure(TestValues.Config(new MockLlm("code"), repl));
        JazThread thread = new();

        Task<object?> first = Jaz.InvokeAsync(new InvokeRequest(thread: thread)).AsTask();
        await entered.Task;
        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Jaz.InvokeAsync(new InvokeRequest(thread: thread)).AsTask());
        release.SetResult();
        Assert.Equal("first", await first);

        Assert.Contains("concurrent", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, thread.Steps);
    }
}
