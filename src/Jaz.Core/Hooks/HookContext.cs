using System.Collections.ObjectModel;

namespace Jaz;

public sealed record HookContext
{
    private static readonly AsyncLocal<HookContext> Ambient = new()
    {
        Value = new HookContext(Array.Empty<Hook>(), Array.Empty<Hook>())
    };

    private HookContext(IReadOnlyList<Hook> hooks, IReadOnlyList<Hook> localActive)
    {
        Hooks = new ReadOnlyCollection<Hook>(hooks.ToArray());
        LocalActive = new ReadOnlyCollection<Hook>(localActive.ToArray());
    }

    public IReadOnlyList<Hook> Hooks { get; init; }

    public IReadOnlyList<Hook> LocalActive { get; init; }

    public static HookContext Current => Ambient.Value ?? new HookContext(Array.Empty<Hook>(), Array.Empty<Hook>());

    internal static IDisposable Activate(Hook hook)
    {
        ArgumentNullException.ThrowIfNull(hook);
        HookContext current = Current;
        EnsureNotActive(current, hook);
        hook.BeginActivation();
        HookContext next = new([.. current.Hooks, hook], current.LocalActive);
        HookContext prior = current;
        Ambient.Value = next;
        try
        {
            hook.Setup();
            return new AmbientScope(prior, hook);
        }
        catch
        {
            Ambient.Value = prior;
            hook.EndActivation();
            throw;
        }
    }

    internal static IDisposable EnterLocal(IReadOnlyList<Hook> hooks)
    {
        ArgumentNullException.ThrowIfNull(hooks);
        HookContext current = Current;
        foreach (Hook hook in hooks)
        {
            EnsureNotActive(current, hook);
            if (!hook.CanActivateLocally)
            {
                throw new HookActivationException($"{hook.GetType().Name} must be activated with Hook.Activate and propagate to nested invokes.");
            }
        }

        for (int index = 0; index < hooks.Count; index++)
        {
            for (int prior = 0; prior < index; prior++)
            {
                if (ReferenceEquals(hooks[index], hooks[prior]))
                {
                    throw new HookActivationException("The same hook instance cannot be passed to one invoke more than once.");
                }
            }
        }

        List<Hook> started = [];
        List<Hook> activated = [];
        HookContext next = new(current.Hooks, [.. current.LocalActive, .. hooks]);
        Ambient.Value = next;
        try
        {
            foreach (Hook hook in hooks)
            {
                hook.BeginActivation();
                activated.Add(hook);
                hook.Setup();
                started.Add(hook);
            }

            return new LocalScope(current, started);
        }
        catch
        {
            Ambient.Value = current;
            try
            {
                Teardown(started, null);
            }
            finally
            {
                foreach (Hook hook in activated)
                {
                    hook.EndActivation();
                }
            }
            throw;
        }
    }

    internal static void EnsureNotActive(HookContext context, Hook hook)
    {
        if (context.Hooks.Any(active => ReferenceEquals(active, hook)))
        {
            throw new HookActivationException($"{hook.GetType().Name} is already active in the ambient hook context.");
        }

        if (context.LocalActive.Any(active => ReferenceEquals(active, hook)))
        {
            throw new HookActivationException($"{hook.GetType().Name} is already active as a local hook.");
        }
    }

    private static void Teardown(IReadOnlyList<Hook> hooks, Exception? exception)
    {
        for (int index = hooks.Count - 1; index >= 0; index--)
        {
            hooks[index].Teardown(exception);
        }
    }

    private sealed class AmbientScope(HookContext prior, Hook hook) : IDisposable
    {
        private int _disposed;

        public void Dispose() => Dispose(null);

        public void Dispose(Exception? exception)
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            try
            {
                hook.Teardown(exception);
            }
            finally
            {
                Ambient.Value = prior;
                hook.EndActivation();
            }
        }
    }

    private sealed class LocalScope(HookContext prior, IReadOnlyList<Hook> started) : IDisposable
    {
        private int _disposed;

        public void Dispose() => Dispose(null);

        public void Dispose(Exception? exception)
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            try
            {
                Teardown(started, exception);
            }
            finally
            {
                Ambient.Value = prior;
                foreach (Hook hook in started)
                {
                    hook.EndActivation();
                }
            }
        }
    }
}
