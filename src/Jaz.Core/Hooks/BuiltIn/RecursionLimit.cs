namespace Jaz;

public sealed class RecursionLimit : Hook
{
    public RecursionLimit(int maximumDepth)
    {
        if (maximumDepth < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumDepth));
        }

        MaximumDepth = maximumDepth;
    }

    public int MaximumDepth { get; }

    public override bool CanActivateLocally => false;

    public override IEnumerable<HookEffect> OnInvokeEnter(InvokeEnter @event)
    {
        if (@event.Depth > MaximumDepth)
        {
            yield return new AbortEffect(
                new RecursionLimitException(
                    $"The invocation depth {@event.Depth} exceeds the configured maximum {MaximumDepth}."));
        }
        else if (@event.Depth == MaximumDepth)
        {
            yield return new DisableRecursionEffect();
        }
    }
}
