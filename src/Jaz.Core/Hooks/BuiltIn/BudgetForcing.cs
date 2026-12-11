using System.Collections.Concurrent;

namespace Jaz;

public sealed class BudgetForcing : Hook
{
    private readonly ConcurrentDictionary<string, int> _forced = new(StringComparer.Ordinal);

    public BudgetForcing(int forcedTerminals, string? message = null)
    {
        if (forcedTerminals < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(forcedTerminals));
        }

        ForcedTerminals = forcedTerminals;
        Message = message ?? "Keep working before returning a final result.";
    }

    public int ForcedTerminals { get; }

    public string Message { get; }

    public override IEnumerable<HookEffect> OnReplExecComplete(ReplExecComplete @event)
    {
        if (@event.ExecResult is not TerminalExecResult || ForcedTerminals == 0)
        {
            yield break;
        }

        int prior = _forced.AddOrUpdate(
            @event.InvokeId,
            1,
            static (_, current) => checked(current + 1)) - 1;
        if (prior < ForcedTerminals)
        {
            BudgetForcingException exception = new(Message);
            yield return new ModifyExecResultEffect(new Continue(Message, exception));
        }
    }

    public override IEnumerable<HookEffect> OnInvokeExit(InvokeExit @event)
    {
        _forced.TryRemove(@event.InvokeId, out _);
        return Array.Empty<HookEffect>();
    }
}
