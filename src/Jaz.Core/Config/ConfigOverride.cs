namespace Jaz;

public sealed record ConfigOverride
{
    private int _activation;

    public ConfigOverride(ILlm? llm = null, IRepl? repl = null, IProtocol? protocol = null)
    {
        Llm = llm;
        Repl = repl;
        Protocol = protocol;
    }

    public ILlm? Llm { get; init; }

    public IRepl? Repl { get; init; }

    public IProtocol? Protocol { get; init; }

    public bool IsEmpty => Llm is null && Repl is null && Protocol is null;

    public JazConfig Apply(JazConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return IsEmpty
            ? config
            : new JazConfig(Llm ?? config.Llm, Repl ?? config.Repl, Protocol ?? config.Protocol);
    }

    public IDisposable Enter()
    {
        if (Interlocked.CompareExchange(ref _activation, 1, 0) != 0)
        {
            throw new ConfigOverrideActivationException("A configuration override can have only one live activation.");
        }

        try
        {
            IDisposable scope = ConfigRuntime.Enter(this);
            return new Activation(this, scope);
        }
        catch
        {
            Interlocked.Exchange(ref _activation, 0);
            throw;
        }
    }

    private sealed class Activation(ConfigOverride owner, IDisposable scope) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                throw new ConfigOverrideActivationException("A configuration override lease was disposed more than once.");
            }

            scope.Dispose();
            Interlocked.Exchange(ref owner._activation, 0);
        }
    }
}
