namespace Jaz;

public abstract class LlmBase : ILlm
{
    private readonly Func<Exception, bool>? _additionalRetryClassifier;

    protected LlmBase(
        ModelInfo modelInfo,
        RetryPolicy? retryPolicy = null,
        Func<Exception, bool>? additionalRetryClassifier = null)
    {
        ModelInfo = modelInfo ?? throw new ArgumentNullException(nameof(modelInfo));
        RetryPolicy = retryPolicy ?? new RetryPolicy();
        _additionalRetryClassifier = additionalRetryClassifier;
    }

    protected LlmBase(ModelInfo modelInfo, RetryPolicy retryPolicy)
        : this(modelInfo, retryPolicy, null)
    {
    }

    public ModelInfo ModelInfo { get; }

    public RetryPolicy RetryPolicy { get; }

    public async ValueTask<LlmResponse> CompleteAsync(
        IReadOnlyList<JazMessage> messages,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(messages);

        int totalRetries = 0;
        Dictionary<LlmFailureKind, int> kindRetries = [];
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return await SendAsync(messages, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (CanRetry(exception))
            {
                LlmFailureKind kind = GetFailureKind(exception);
                if (totalRetries >= RetryPolicy.MaxRetries)
                {
                    throw;
                }

                int kindCount = kindRetries.GetValueOrDefault(kind);
                if (RetryPolicy.Limits.TryGetValue(kind, out int limit) && kindCount >= limit)
                {
                    throw;
                }

                TimeSpan delay = GetDelay(exception, totalRetries);
                if (exception is LlmException { RetryAfter: { } retryAfter } &&
                    retryAfter > RetryPolicy.RetryAfterMaximum)
                {
                    throw;
                }

                int nextAttempt = totalRetries + 2;
                LlmRetryObserver.Publish(new LlmRetryObservation(exception, kind, nextAttempt, delay));
                totalRetries++;
                kindRetries[kind] = kindCount + 1;
                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    protected abstract ValueTask<LlmResponse> SendAsync(
        IReadOnlyList<JazMessage> messages,
        CancellationToken cancellationToken);

    protected virtual bool IsRetryable(Exception exception) =>
        exception is LlmException { FailureKind: LlmFailureKind.RateLimit
            or LlmFailureKind.Server
            or LlmFailureKind.InternalServer
            or LlmFailureKind.Overloaded
            or LlmFailureKind.Connection
            or LlmFailureKind.Timeout
            or LlmFailureKind.ResponseValidation };

    private bool CanRetry(Exception exception)
    {
        if (exception is LlmException { IsRetryable: bool providerVerdict })
        {
            return providerVerdict;
        }

        return IsRetryable(exception) || (_additionalRetryClassifier?.Invoke(exception) ?? false);
    }

    private static LlmFailureKind GetFailureKind(Exception exception) =>
        exception is LlmException llmException ? llmException.FailureKind : LlmFailureKind.Unknown;

    private TimeSpan GetDelay(Exception exception, int retryIndex)
    {
        TimeSpan delay;
        if (exception is LlmException { RetryAfter: { } retryAfter })
        {
            delay = retryAfter;
        }
        else
        {
            double scale = Math.Pow(2, retryIndex);
            double ticks = RetryPolicy.MinimumDelay.Ticks * scale;
            delay = TimeSpan.FromTicks((long)Math.Min(ticks, RetryPolicy.MaximumDelay.Ticks));
        }

        if (RetryPolicy.PositiveJitterFraction == 0 || delay == TimeSpan.Zero)
        {
            return delay;
        }

        double factor = 1 + Random.Shared.NextDouble() * RetryPolicy.PositiveJitterFraction;
        return TimeSpan.FromTicks((long)(delay.Ticks * factor));
    }
}
