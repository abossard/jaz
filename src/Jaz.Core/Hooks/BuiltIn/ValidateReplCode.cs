using System.Collections.Concurrent;

namespace Jaz;

public sealed class ValidateReplCode : Hook
{
    private readonly Func<string, string?> _validator;
    private readonly ConcurrentDictionary<string, int> _failures = new(StringComparer.Ordinal);

    public ValidateReplCode(Func<string, string?> validator, int? maxFailures = null)
    {
        _validator = validator ?? throw new ArgumentNullException(nameof(validator));
        if (maxFailures < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxFailures));
        }

        MaxFailures = maxFailures;
    }

    public ValidateReplCode(Func<string, bool> validator, int? maxFailures = null)
        : this(code => validator(code) ? null : "The proposed REPL code did not pass validation.", maxFailures)
    {
        ArgumentNullException.ThrowIfNull(validator);
    }

    public int? MaxFailures { get; }

    public override IEnumerable<HookEffect> OnReplExecSend(ReplExecSend @event)
    {
        string? error = _validator(@event.Code);
        if (error is null)
        {
            yield break;
        }

        int failures = _failures.AddOrUpdate(
            @event.InvokeId,
            1,
            static (_, current) => checked(current + 1));
        JazException exception = new RejectedReplCodeException(error);
        if (MaxFailures is int maximum && failures >= maximum)
        {
            yield return new AbortEffect(exception);
        }
        else
        {
            yield return new SupplyExecResultEffect(new Continue(error, exception));
        }
    }

    public override IEnumerable<HookEffect> OnInvokeExit(InvokeExit @event)
    {
        _failures.TryRemove(@event.InvokeId, out _);
        return Array.Empty<HookEffect>();
    }

    private sealed class RejectedReplCodeException(string message) : JazException(message);
}
