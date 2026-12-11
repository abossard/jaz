namespace Jaz;

public abstract class Hook : IDisposable
{
    private static readonly IReadOnlyList<HookEffect> NoEffects = Array.Empty<HookEffect>();
    private IDisposable? _activation;
    private int _liveActivation;

    public virtual bool CanActivateLocally => true;

    public virtual IReadOnlyDictionary<string, object?> BlackboardSeed { get; } =
        new System.Collections.ObjectModel.ReadOnlyDictionary<string, object?>(
            new Dictionary<string, object?>(StringComparer.Ordinal));

    public virtual IReadOnlySet<string> ReservedInputNames { get; } =
        new HashSet<string>(StringComparer.Ordinal);

    public virtual IReadOnlySet<string> ReservedNamespaceNames { get; } =
        new HashSet<string>(StringComparer.Ordinal);

    public virtual IReadOnlySet<string> ReservedLlmResponseFields { get; } =
        new HashSet<string>(StringComparer.Ordinal);

    public virtual IReadOnlySet<string> ReservedBlackboardKeys { get; } =
        new HashSet<string>(StringComparer.Ordinal);

    public virtual bool ReservesLlmResponse => false;

    public virtual bool ReservesExecReturn => false;

    public virtual bool ReservesInvokeReturn => false;

    public IDisposable Activate()
    {
        if (_activation is not null)
        {
            throw new HookActivationException("A hook instance has one live activation.");
        }

        IDisposable activation = HookContext.Activate(this);
        _activation = activation;
        return this;
    }

    public virtual void Setup()
    {
    }

    public virtual void Teardown(Exception? exception)
    {
    }

    internal void BeginActivation()
    {
        if (Interlocked.CompareExchange(ref _liveActivation, 1, 0) != 0)
        {
            throw new HookActivationException("A hook instance can have only one live activation.");
        }
    }

    internal void EndActivation() => Interlocked.Exchange(ref _liveActivation, 0);

    public virtual IEnumerable<HookEffect> OnAny(HookEvent @event) => NoEffects;

    public virtual IEnumerable<HookEffect> OnInvokeEnter(InvokeEnter @event) => NoEffects;

    public virtual IEnumerable<HookEffect> OnInvokeSend(InvokeSend @event) => NoEffects;

    public virtual IEnumerable<HookEffect> OnInvokeComplete(InvokeComplete @event) => NoEffects;

    public virtual IEnumerable<HookEffect> OnInvokeExit(InvokeExit @event) => NoEffects;

    public virtual IEnumerable<HookEffect> OnLlmQueryEnter(LlmQueryEnter @event) => NoEffects;

    public virtual IEnumerable<HookEffect> OnLlmQuerySend(LlmQuerySend @event) => NoEffects;

    public virtual IEnumerable<HookEffect> OnLlmQueryComplete(LlmQueryComplete @event) => NoEffects;

    public virtual IEnumerable<HookEffect> OnLlmQueryRetry(LlmQueryRetry @event) => NoEffects;

    public virtual IEnumerable<HookEffect> OnLlmQueryExit(LlmQueryExit @event) => NoEffects;

    public virtual IEnumerable<HookEffect> OnReplExecEnter(ReplExecEnter @event) => NoEffects;

    public virtual IEnumerable<HookEffect> OnReplExecSend(ReplExecSend @event) => NoEffects;

    public virtual IEnumerable<HookEffect> OnReplExecComplete(ReplExecComplete @event) => NoEffects;

    public virtual IEnumerable<HookEffect> OnReplExecExit(ReplExecExit @event) => NoEffects;

    public void Dispose()
    {
        IDisposable? activation = Interlocked.Exchange(ref _activation, null);
        if (activation is not null)
        {
            activation.Dispose();
        }
    }
}
