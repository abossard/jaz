namespace Jaz;

public sealed class IterationLimit : Hook
{
    public IterationLimit(int maximum, int warningHeadroom = 0, string? warningText = null)
    {
        if (maximum < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maximum));
        }

        if (warningHeadroom < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(warningHeadroom));
        }

        Maximum = maximum;
        WarningHeadroom = warningHeadroom;
        WarningText = warningText;
    }

    public int Maximum { get; }

    public int WarningHeadroom { get; }

    public string? WarningText { get; }

    public override IEnumerable<HookEffect> OnLlmQueryEnter(LlmQueryEnter @event)
    {
        if (@event.Iteration >= Maximum)
        {
            yield return new AbortEffect(
                new IterationLimitExhaustedException($"The invocation reached its {Maximum}-iteration limit."));
            yield break;
        }

        int remaining = Maximum - @event.Iteration;
        if (WarningHeadroom > 0 && remaining <= WarningHeadroom)
        {
            string warning = WarningText ?? $"This invocation has {remaining} iteration(s) remaining.";
            yield return new AddMessagesEffect(
                [new JazMessage(MessageRole.User, warning, MessageProvenance.Hook)]);
        }
    }
}
