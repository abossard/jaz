namespace Jaz;

public sealed record JazConfig
{
    public JazConfig(ILlm llm, IRepl repl, IProtocol protocol)
    {
        Llm = llm ?? throw new ArgumentNullException(nameof(llm));
        Repl = repl ?? throw new ArgumentNullException(nameof(repl));
        Protocol = protocol ?? throw new ArgumentNullException(nameof(protocol));
    }

    public ILlm Llm { get; init; }

    public IRepl Repl { get; init; }

    public IProtocol Protocol { get; init; }
}
