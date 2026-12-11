namespace Jaz;

public sealed class MockLlm : LlmBase
{
    private readonly Func<IReadOnlyList<JazMessage>, CancellationToken, ValueTask<LlmResponse>> _send;
    private int _callCount;

    public MockLlm(string content, ModelInfo? modelInfo = null)
        : this((_, _) => new ValueTask<LlmResponse>(new LlmResponse(content, 0, 0, 0, 0m)), modelInfo)
    {
    }

    public MockLlm(
        Func<IReadOnlyList<JazMessage>, LlmResponse> responder,
        ModelInfo? modelInfo = null)
        : this((messages, _) => new ValueTask<LlmResponse>((responder ?? throw new ArgumentNullException(nameof(responder)))(messages)), modelInfo)
    {
    }

    public MockLlm(
        Func<IReadOnlyList<JazMessage>, CancellationToken, ValueTask<LlmResponse>> responder,
        ModelInfo? modelInfo = null)
        : base(modelInfo ?? new ModelInfo("mock", null, true), new RetryPolicy(maxRetries: 0))
    {
        _send = responder ?? throw new ArgumentNullException(nameof(responder));
    }

    public MockLlm(
        IEnumerable<LlmResponse> responses,
        ModelInfo? modelInfo = null)
        : this(CreateSequenceResponder(responses), modelInfo)
    {
    }

    public int CallCount => Volatile.Read(ref _callCount);

    protected override ValueTask<LlmResponse> SendAsync(
        IReadOnlyList<JazMessage> messages,
        CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _callCount);
        return _send(messages, cancellationToken);
    }

    private static Func<IReadOnlyList<JazMessage>, CancellationToken, ValueTask<LlmResponse>> CreateSequenceResponder(
        IEnumerable<LlmResponse> responses)
    {
        ArgumentNullException.ThrowIfNull(responses);
        Queue<LlmResponse> queue = new(responses);
        object sync = new();
        return (_, _) =>
        {
            lock (sync)
            {
                if (!queue.TryDequeue(out LlmResponse? response))
                {
                    throw new InvalidOperationException("The mock response sequence is exhausted.");
                }

                return new ValueTask<LlmResponse>(response);
            }
        };
    }
}
