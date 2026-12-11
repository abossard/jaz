using System.Collections.Concurrent;

namespace Jaz;

public sealed class ReturnType<T> : Hook
{
    private readonly ConcurrentDictionary<string, int> _failures = new(StringComparer.Ordinal);

    public ReturnType(JazTypeDescriptor<T>? descriptor = null, int? maxFailures = null)
    {
        if (maxFailures < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxFailures));
        }

        Descriptor = descriptor ?? JazTypeRegistry.Get<T>();
        MaxFailures = maxFailures;
    }

    public JazTypeDescriptor<T> Descriptor { get; }

    public int? MaxFailures { get; }

    public override IEnumerable<HookEffect> OnLlmQueryEnter(LlmQueryEnter @event)
    {
        if (@event.Iteration == 0)
        {
            yield return new AddMessagesEffect(
                [new JazMessage(MessageRole.System, Descriptor.ContractDescription, MessageProvenance.Hook)],
                persistent: true);
        }
    }

    public override IEnumerable<HookEffect> OnReplExecComplete(ReplExecComplete @event)
    {
        if (@event.ExecResult is not Return returned || Descriptor.IsInstance(returned.Value))
        {
            yield break;
        }

        int failures = _failures.AddOrUpdate(
            @event.InvokeId,
            1,
            static (_, current) => checked(current + 1));
        ReturnTypeException exception = new($"Expected the final return value to be {Descriptor.Name}.");
        if (MaxFailures is int maximum && failures >= maximum)
        {
            yield return new ModifyExecResultEffect(new Raise(exception));
            yield break;
        }

        yield return new ModifyExecResultEffect(new Continue(exception.Message, exception));
    }

    public override IEnumerable<HookEffect> OnInvokeComplete(InvokeComplete @event)
    {
        if (@event.Result is Return returned && !Descriptor.IsInstance(returned.Value))
        {
            yield return new ModifyInvokeResultEffect(
                new Raise(new ReturnTypeException($"Expected the final return value to be {Descriptor.Name}.")));
        }
    }

    public override IEnumerable<HookEffect> OnInvokeExit(InvokeExit @event)
    {
        _failures.TryRemove(@event.InvokeId, out _);
        return Array.Empty<HookEffect>();
    }
}
