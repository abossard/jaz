namespace Jaz;

public static class ConfigRuntime
{
    private static readonly Lock BaseSync = new();
    private static readonly AsyncLocal<Layer?> Layers = new();
    private static JazConfig? _base;

    public static JazConfig GetConfig()
    {
        if (TryGetConfig(out JazConfig? config))
        {
            return config!;
        }

        throw new InvalidOperationException("No LLM, REPL, and protocol configuration is active. Call Jaz.Configure first.");
    }

    public static bool TryGetConfig(out JazConfig? config)
    {
        JazConfig? authored;
        lock (BaseSync)
        {
            authored = _base;
        }

        List<ConfigOverride> ordered = [];
        for (Layer? layer = Layers.Value; layer is not null; layer = layer.Previous)
        {
            ordered.Add(layer.Override);
        }

        ordered.Reverse();
        if (authored is null)
        {
            ILlm? llm = null;
            IRepl? repl = null;
            IProtocol? protocol = null;
            foreach (ConfigOverride layer in ordered)
            {
                llm = layer.Llm ?? llm;
                repl = layer.Repl ?? repl;
                protocol = layer.Protocol ?? protocol;
            }

            if (llm is null || repl is null || protocol is null)
            {
                config = null;
                return false;
            }

            config = new JazConfig(llm, repl, protocol);
            return true;
        }

        JazConfig result = authored;
        foreach (ConfigOverride layer in ordered)
        {
            result = layer.Apply(result);
        }

        config = result;
        return true;
    }

    public static void Configure(JazConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        RejectAgentCode();
        lock (BaseSync)
        {
            _base = config;
        }
    }

    public static void Configure(ConfigOverride update)
    {
        ArgumentNullException.ThrowIfNull(update);
        RejectAgentCode();
        lock (BaseSync)
        {
            if (update.IsEmpty)
            {
                return;
            }

            if (_base is null)
            {
                if (update is not { Llm: not null, Repl: not null, Protocol: not null })
                {
                    throw new InvalidOperationException("The first configuration must provide an LLM, a REPL, and a protocol.");
                }

                _base = new JazConfig(update.Llm, update.Repl, update.Protocol);
                return;
            }

            _base = update.Apply(_base);
        }
    }

    internal static IDisposable Enter(ConfigOverride update)
    {
        ArgumentNullException.ThrowIfNull(update);
        Layer? prior = Layers.Value;
        Layer entered = new(update, prior);
        Layers.Value = entered;
        return new Scope(entered, prior);
    }

    private static void RejectAgentCode()
    {
        if (AgentExecutionContext.IsAgentCode)
        {
            throw new InvalidOperationException("JAZ configuration cannot be changed from agent code.");
        }
    }

    private sealed record Layer(ConfigOverride Override, Layer? Previous);

    private sealed class Scope(Layer entered, Layer? prior) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                if (!ReferenceEquals(Layers.Value, entered))
                {
                    throw new ConfigOverrideActivationException("Configuration override scopes must be disposed in stack order.");
                }

                Layers.Value = prior;
            }
        }
    }
}
