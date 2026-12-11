using System.Collections.Concurrent;

namespace Jaz;

public sealed class ContextWindowWarning : Hook
{
    private readonly ConcurrentDictionary<string, long> _lastPromptTokens = new(StringComparer.Ordinal);

    public ContextWindowWarning(
        int remainingTokens = 4_000,
        string? warningText = null)
    {
        if (remainingTokens < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(remainingTokens));
        }

        RemainingTokens = remainingTokens;
        WarningText = warningText;
    }

    public int RemainingTokens { get; }

    public string? WarningText { get; }

    public override IEnumerable<HookEffect> OnLlmQueryEnter(LlmQueryEnter @event)
    {
        if (@event.Config.Llm.ModelInfo.MaxInputTokens is not int maximum ||
            !_lastPromptTokens.TryGetValue(@event.InvokeId, out long used))
        {
            yield break;
        }

        long remaining = maximum - used;
        if (remaining > RemainingTokens)
        {
            yield break;
        }

        string text = WarningText ?? $"The current conversation has approximately {Math.Max(0, remaining)} input tokens remaining.";
        yield return new AddMessagesEffect(
            [new JazMessage(MessageRole.User, text, MessageProvenance.Hook)]);
    }

    public override IEnumerable<HookEffect> OnLlmQueryExit(LlmQueryExit @event)
    {
        if (@event.Outcome is Completed<LlmResponse> { Result.PromptTokens: long promptTokens })
        {
            _lastPromptTokens[@event.InvokeId] = promptTokens;
        }

        return Array.Empty<HookEffect>();
    }

    public override IEnumerable<HookEffect> OnInvokeExit(InvokeExit @event)
    {
        _lastPromptTokens.TryRemove(@event.InvokeId, out _);
        return Array.Empty<HookEffect>();
    }
}
