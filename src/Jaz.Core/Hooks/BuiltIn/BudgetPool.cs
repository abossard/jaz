namespace Jaz;

public sealed class BudgetPool : Hook
{
    private readonly Lock _sync = new();
    private readonly HashSet<string> _reservedInvocations = new(StringComparer.Ordinal);
    private decimal _costUsd;
    private int _completedCalls;

    public BudgetPool(decimal? maximumCostUsd = null, int? maximumCalls = null)
    {
        if (maximumCostUsd < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumCostUsd));
        }

        if (maximumCalls < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumCalls));
        }

        if (maximumCostUsd is null && maximumCalls is null)
        {
            throw new ArgumentException("At least one budget limit is required.");
        }

        MaximumCostUsd = maximumCostUsd;
        MaximumCalls = maximumCalls;
    }

    public decimal? MaximumCostUsd { get; }

    public int? MaximumCalls { get; }

    public decimal CostUsd
    {
        get
        {
            lock (_sync)
            {
                return _costUsd;
            }
        }
    }

    public int CompletedCalls
    {
        get
        {
            lock (_sync)
            {
                return _completedCalls;
            }
        }
    }

    public override IReadOnlySet<string> ReservedLlmResponseFields { get; } =
        new HashSet<string>(["CostUsd"], StringComparer.Ordinal);

    public override IEnumerable<HookEffect> OnLlmQueryEnter(LlmQueryEnter @event)
    {
        BudgetPoolExhaustedException? exhausted = null;
        lock (_sync)
        {
            if (MaximumCalls is int callLimit &&
                _completedCalls + _reservedInvocations.Count >= callLimit)
            {
                exhausted = new BudgetPoolExhaustedException(
                    $"The shared call budget of {callLimit} is exhausted.");
            }
            else if (MaximumCostUsd is decimal costLimit && _costUsd >= costLimit)
            {
                exhausted = new BudgetPoolExhaustedException(
                    $"The shared cost budget of {costLimit} USD is exhausted.");
            }
            else
            {
                _reservedInvocations.Add(@event.InvokeId);
            }
        }

        return exhausted is null ? Array.Empty<HookEffect>() : [new AbortEffect(exhausted)];
    }

    public override IEnumerable<HookEffect> OnLlmQueryExit(LlmQueryExit @event)
    {
        decimal? cost = @event.Outcome is Completed<LlmResponse> completed
            ? completed.Result.CostUsd
            : null;
        Exception? exhaustion = null;
        bool unpriced = false;

        lock (_sync)
        {
            if (!_reservedInvocations.Remove(@event.InvokeId))
            {
                return Array.Empty<HookEffect>();
            }

            if (@event.Outcome is Completed<LlmResponse>)
            {
                _completedCalls++;
                if (MaximumCostUsd.HasValue)
                {
                    if (cost is decimal amount)
                    {
                        _costUsd += amount;
                        if (_costUsd > MaximumCostUsd.Value)
                        {
                            exhaustion = new BudgetPoolExhaustedException(
                                $"The shared cost budget of {MaximumCostUsd.Value} USD was exceeded.");
                        }
                    }
                    else
                    {
                        unpriced = true;
                    }
                }
            }
        }

        if (unpriced)
        {
            return [new AbortEffect(new ModelPricingUnavailableException(
                "The model did not report a cost, so the shared cost budget cannot be enforced."))];
        }

        return exhaustion is null ? Array.Empty<HookEffect>() : [new AbortEffect(exhaustion)];
    }

    public override IEnumerable<HookEffect> OnInvokeExit(InvokeExit @event)
    {
        lock (_sync)
        {
            _reservedInvocations.Remove(@event.InvokeId);
        }

        return Array.Empty<HookEffect>();
    }
}
