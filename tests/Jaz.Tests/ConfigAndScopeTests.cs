using Xunit;

namespace Jaz.Tests;

public sealed class ConfigAndScopeTests
{
    [Theory]
    [InlineData("outer", "inner")]
    [InlineData("alpha", "omega")]
    public async Task AmbientConfigOverride_nests_with_inner_precedence(
        string outerName,
        string innerName)
    {
        MockLlm baseline = new("base");
        MockLlm outer = new("outer", new ModelInfo(outerName));
        MockLlm inner = new("inner", new ModelInfo(innerName));
        JazConfig baseConfig = TestValues.Config(baseline);
        Jaz.Configure(baseConfig);

        Assert.Same(baseline, Jaz.GetConfig().Llm);
        using (new ConfigOverride(llm: outer).Enter())
        {
            Assert.Same(outer, Jaz.GetConfig().Llm);
            using (new ConfigOverride(llm: inner).Enter())
            {
                Assert.Equal(innerName, Jaz.GetConfig().Llm.ModelInfo.Name);
                Assert.Same(inner, Jaz.GetConfig().Llm);
            }

            Assert.Equal(outerName, Jaz.GetConfig().Llm.ModelInfo.Name);
            Assert.Same(outer, Jaz.GetConfig().Llm);
        }

        Assert.Same(baseConfig, Jaz.GetConfig());
        await Task.CompletedTask;
    }

    [Fact]
    public async Task RequestConfigOverride_does_not_propagate_to_child_invocation()
    {
        MockLlm ambient = new("ambient");
        MockLlm local = new("local");
        ProbeRepl repl = new(
            async (state, _) =>
            {
                SubinvokeBinding child = state.Initialization.Subinvoke
                    ?? throw new InvalidOperationException("Missing sub-invoke.");
                await child.InvokeAsync(
                    new Dictionary<string, object?> { ["child"] = 1 }).AsTask();
                return new Return("parent");
            },
            (_, _) => new ValueTask<ExecResult>(new Return("child")));
        Jaz.Configure(TestValues.Config(ambient, repl));
        ObservingHook observer = new();
        using IDisposable activated = observer.Activate();

        object? result = await Jaz.InvokeAsync(
            new InvokeRequest(configOverride: new ConfigOverride(llm: local)));

        Assert.Equal("parent", result);
        InvokeEnter[] entries = observer.Events.OfType<InvokeEnter>()
            .OrderBy(static @event => @event.Depth)
            .ToArray();
        Assert.Equal(2, entries.Length);
        Assert.Same(local, entries[0].Config.Llm);
        Assert.Same(ambient, entries[1].Config.Llm);
    }

    [Fact]
    public async Task ConfigOverrides_remain_isolated_between_concurrent_async_tasks()
    {
        MockLlm baseline = new("base");
        MockLlm left = new("left");
        MockLlm right = new("right");
        Jaz.Configure(TestValues.Config(baseline));
        using Barrier barrier = new(2);

        ILlm[][] values = await Task.WhenAll(
            ReadOverrideAsync(left, barrier),
            ReadOverrideAsync(right, barrier));
        Assert.All(values, pair =>
        {
            Assert.NotSame(pair[0], pair[1]);
            Assert.Equal(2, pair.Distinct(ReferenceEqualityComparer.Instance).Count());
        });
        Assert.Contains(left, values.Select(static pair => pair[0]), ReferenceEqualityComparer.Instance);
        Assert.Contains(right, values.Select(static pair => pair[0]), ReferenceEqualityComparer.Instance);
        Assert.All(values, pair => Assert.Same(baseline, pair[1]));

        static async Task<ILlm[]> ReadOverrideAsync(ILlm llm, Barrier barrier)
        {
            await Task.Yield();
            IDisposable lease = new ConfigOverride(llm: llm).Enter();
            barrier.SignalAndWait();
            ILlm inside = Jaz.GetConfig().Llm;
            await Task.Yield();
            lease.Dispose();
            return [inside, Jaz.GetConfig().Llm];
        }
    }

    [Fact]
    public async Task Scope_inner_binding_shadows_outer_binding_and_snapshot_preserves_scope()
    {
        object outer = new();
        object inner = new();
        ProbeRepl repl = new(new Return("done"));
        Jaz.Configure(TestValues.Config(repl: repl));

        using (JazScope.Enter(new Dictionary<string, object?> { ["value"] = outer }))
        {
            Assert.Equal(outer, await CaptureNamespaceAsync(repl, expectedDepth: 0));
            using (JazScope.Enter(new Dictionary<string, object?> { ["value"] = inner }))
            {
                Assert.Equal(inner, await CaptureNamespaceAsync(repl, expectedDepth: 1));
            }

            Assert.Equal(outer, await CaptureNamespaceAsync(repl, expectedDepth: 2));
        }

        static async Task<object?> CaptureNamespaceAsync(ProbeRepl repl, int expectedDepth)
        {
            await Jaz.InvokeAsync(new InvokeRequest());
            return repl.States[expectedDepth].Namespace["value"];
        }
    }

    [Fact]
    public async Task Invoke_rejects_explicit_input_that_collides_with_scope()
    {
        Jaz.Configure(TestValues.Config());
        using IDisposable scope = JazScope.Enter(
            new KeyValuePair<string, object?>("shared", 1));

        ReplInputConflictException exception = await Assert.ThrowsAsync<ReplInputConflictException>(
            () => Jaz.InvokeAsync(
                new InvokeRequest(new Dictionary<string, object?> { ["shared"] = 2 })).AsTask());

        Assert.Contains("shared", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConfigOverride_rejects_duplicate_live_activation(bool concurrent)
    {
        ConfigOverride update = new(llm: new MockLlm("update"));
        Jaz.Configure(TestValues.Config());

        if (!concurrent)
        {
            using IDisposable concurrentLease = update.Enter();
            Assert.Throws<ConfigOverrideActivationException>(() => update.Enter());
            return;
        }

        using IDisposable first = update.Enter();
        ConfigOverrideActivationException exception =
            await Assert.ThrowsAsync<ConfigOverrideActivationException>(
                () => Task.Run(() => update.Enter()));
        Assert.Contains("one live activation", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Global_base_update_is_hidden_by_active_shadow_until_disposal()
    {
        MockLlm original = new("original");
        MockLlm shadow = new("shadow");
        MockLlm updated = new("updated");
        IRepl repl = new ProbeRepl();
        IProtocol protocol = new CodeOnlyProtocol();
        Jaz.Configure(new JazConfig(original, repl, protocol));

        using (new ConfigOverride(llm: shadow).Enter())
        {
            Jaz.Configure(new ConfigOverride(llm: updated));
            Assert.Same(shadow, Jaz.GetConfig().Llm);
            Assert.Same(repl, Jaz.GetConfig().Repl);
        }

        JazConfig effective = Jaz.GetConfig();
        Assert.Same(updated, effective.Llm);
        Assert.Same(repl, effective.Repl);
        Assert.Same(protocol, effective.Protocol);
    }

    [Fact]
    public async Task Configure_is_refused_while_REPL_code_is_marked_as_agent_code()
    {
        ProbeRepl repl = new(
            (_, _) =>
            {
                InvalidOperationException error = Assert.Throws<InvalidOperationException>(
                    () => Jaz.Configure(llm: new MockLlm("replacement")));
                Assert.Contains("agent code", error.Message, StringComparison.Ordinal);
                return new ValueTask<ExecResult>(new Return("ok"));
            });
        Jaz.Configure(TestValues.Config(repl: repl));

        object? result = await Jaz.InvokeAsync(new InvokeRequest());

        Assert.Equal("ok", result);
    }
}
