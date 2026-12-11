using System.Collections.Concurrent;

namespace Jaz;

public sealed class TrajectoryReplay : Hook
{
    private readonly ConcurrentQueue<Queue<LlmResponse>> _trajectories = new();
    private readonly ConcurrentDictionary<string, Queue<LlmResponse>> _active = new(StringComparer.Ordinal);

    public TrajectoryReplay(IEnumerable<LlmResponse> responses)
        : this([responses ?? throw new ArgumentNullException(nameof(responses))])
    {
    }

    public TrajectoryReplay(IEnumerable<IEnumerable<LlmResponse>> trajectories)
    {
        ArgumentNullException.ThrowIfNull(trajectories);
        foreach (IEnumerable<LlmResponse> trajectory in trajectories)
        {
            _trajectories.Enqueue(new Queue<LlmResponse>(
                trajectory ?? throw new ArgumentException("A replay trajectory cannot be null.", nameof(trajectories))));
        }
    }

    public int Remaining => _trajectories.Sum(static queue => queue.Count) + _active.Values.Sum(static queue => queue.Count);

    public override bool ReservesLlmResponse => true;

    public override IEnumerable<HookEffect> OnInvokeEnter(InvokeEnter @event)
    {
        if (!_trajectories.TryDequeue(out Queue<LlmResponse>? trajectory) ||
            !_active.TryAdd(@event.InvokeId, trajectory))
        {
            throw new InvalidOperationException("No trajectory replay is available for this invoke.");
        }

        return Array.Empty<HookEffect>();
    }

    public override IEnumerable<HookEffect> OnLlmQuerySend(LlmQuerySend @event)
    {
        if (!_active.TryGetValue(@event.InvokeId, out Queue<LlmResponse>? trajectory) ||
            !trajectory.TryDequeue(out LlmResponse? response))
        {
            throw new InvalidOperationException("The trajectory replay response queue is exhausted for this invoke.");
        }

        yield return new SupplyLlmResponseEffect(response);
    }

    public override IEnumerable<HookEffect> OnInvokeExit(InvokeExit @event)
    {
        _active.TryRemove(@event.InvokeId, out _);
        return Array.Empty<HookEffect>();
    }
}
