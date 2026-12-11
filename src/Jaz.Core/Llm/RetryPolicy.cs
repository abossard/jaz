namespace Jaz;

public sealed record RetryPolicy
{
    public RetryPolicy(
        int maxRetries = 10,
        TimeSpan? minimumDelay = null,
        TimeSpan? maximumDelay = null,
        TimeSpan? retryAfterMaximum = null,
        double positiveJitterFraction = 0.25,
        IReadOnlyDictionary<LlmFailureKind, int>? limits = null)
    {
        if (maxRetries < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxRetries));
        }

        MinimumDelay = minimumDelay ?? TimeSpan.FromSeconds(4);
        MaximumDelay = maximumDelay ?? TimeSpan.FromSeconds(60);
        RetryAfterMaximum = retryAfterMaximum ?? TimeSpan.FromSeconds(120);
        if (MinimumDelay < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(minimumDelay));
        }

        if (MaximumDelay < MinimumDelay)
        {
            throw new ArgumentException("Maximum delay must not be shorter than the minimum delay.", nameof(maximumDelay));
        }

        if (RetryAfterMaximum < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(retryAfterMaximum));
        }

        if (positiveJitterFraction is < 0 or > 1 || double.IsNaN(positiveJitterFraction) || double.IsInfinity(positiveJitterFraction))
        {
            throw new ArgumentOutOfRangeException(nameof(positiveJitterFraction));
        }

        if (limits is not null)
        {
            foreach (KeyValuePair<LlmFailureKind, int> limit in limits)
            {
                if (limit.Value < 0 || limit.Value > maxRetries)
                {
                    throw new ArgumentOutOfRangeException(nameof(limits), "Retry limits must be between zero and the total retry limit.");
                }
            }
        }

        MaxRetries = maxRetries;
        PositiveJitterFraction = positiveJitterFraction;
        Limits = new System.Collections.ObjectModel.ReadOnlyDictionary<LlmFailureKind, int>(
            limits is null
                ? new Dictionary<LlmFailureKind, int>()
                : new Dictionary<LlmFailureKind, int>(limits));
    }

    public int MaxRetries { get; init; }

    public TimeSpan MinimumDelay { get; init; }

    public TimeSpan MaximumDelay { get; init; }

    public TimeSpan RetryAfterMaximum { get; init; }

    public double PositiveJitterFraction { get; init; }

    public IReadOnlyDictionary<LlmFailureKind, int> Limits { get; init; }
}
