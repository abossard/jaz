using System.Collections.Concurrent;

namespace Jaz;

public sealed class ValidateReturn<T> : Hook
{
    private readonly Func<T, string?> _validator;
    private readonly ConcurrentDictionary<string, int> _failures = new(StringComparer.Ordinal);

    public ValidateReturn(
        Func<T, string?> validator,
        JazTypeDescriptor<T>? descriptor = null,
        int? maxFailures = null)
    {
        _validator = validator ?? throw new ArgumentNullException(nameof(validator));
        Descriptor = descriptor ?? JazTypeRegistry.Get<T>();
        MaxFailures = maxFailures;
        if (maxFailures < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxFailures));
        }
    }

    public ValidateReturn(
        Func<T, bool> validator,
        JazTypeDescriptor<T>? descriptor = null,
        int? maxFailures = null)
        : this(value => validator(value) ? null : "The return value did not pass validation.", descriptor, maxFailures)
    {
        ArgumentNullException.ThrowIfNull(validator);
    }

    public JazTypeDescriptor<T> Descriptor { get; }

    public int? MaxFailures { get; }

    public override IEnumerable<HookEffect> OnReplExecComplete(ReplExecComplete @event)
    {
        if (@event.ExecResult is not Return returned || !Descriptor.IsInstance(returned.Value))
        {
            yield break;
        }

        string? error = _validator(Descriptor.Require(returned.Value));
        if (error is null)
        {
            yield break;
        }

        int failures = _failures.AddOrUpdate(
            @event.InvokeId,
            1,
            static (_, current) => checked(current + 1));
        JazException exception = new RejectedReturnException(error);
        if (MaxFailures is int maximum && failures >= maximum)
        {
            yield return new ModifyExecResultEffect(new Raise(exception));
        }
        else
        {
            yield return new ModifyExecResultEffect(new Continue(error, exception));
        }
    }

    public override IEnumerable<HookEffect> OnInvokeComplete(InvokeComplete @event)
    {
        if (@event.Result is Return returned && Descriptor.IsInstance(returned.Value))
        {
            string? error = _validator(Descriptor.Require(returned.Value));
            if (error is not null)
            {
                yield return new ModifyInvokeResultEffect(new Raise(new RejectedReturnException(error)));
            }
        }
    }

    public override IEnumerable<HookEffect> OnInvokeExit(InvokeExit @event)
    {
        _failures.TryRemove(@event.InvokeId, out _);
        return Array.Empty<HookEffect>();
    }

    private sealed class RejectedReturnException(string message) : JazException(message);
}
