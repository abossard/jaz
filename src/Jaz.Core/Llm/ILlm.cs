namespace Jaz;

public interface ILlm
{
    ModelInfo ModelInfo { get; }

    ValueTask<LlmResponse> CompleteAsync(
        IReadOnlyList<JazMessage> messages,
        CancellationToken cancellationToken = default);
}
