using Xunit;

namespace Jaz.Tests;

public sealed class RetryAndLlmTests
{
    [Theory]
    [InlineData(LlmFailureKind.RateLimit, true)]
    [InlineData(LlmFailureKind.Server, true)]
    [InlineData(LlmFailureKind.Connection, true)]
    [InlineData(LlmFailureKind.ResponseValidation, true)]
    [InlineData(LlmFailureKind.Authentication, false)]
    [InlineData(LlmFailureKind.BadRequest, false)]
    public async Task RetryPolicy_uses_failure_class_defaults(
        LlmFailureKind kind,
        bool retried)
    {
        LlmException failure = Failure(kind);
        RetryProbe llm = new(
            attempt => attempt == 1
                ? ValueTask.FromException<LlmResponse>(failure)
                : new ValueTask<LlmResponse>(new LlmResponse("ok")),
            ImmediateRetries(maxRetries: 1));

        if (retried)
        {
            LlmResponse result = await llm.CompleteAsync([]);
            Assert.Equal("ok", result.Content);
            Assert.Equal(2, llm.CallCount);
        }
        else
        {
            LlmException thrown = await Assert.ThrowsAnyAsync<LlmException>(
                () => llm.CompleteAsync([]).AsTask());
            Assert.Same(failure, thrown);
            Assert.Equal(1, llm.CallCount);
        }
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task Provider_retry_verdict_overrides_exception_class(
        bool forceAuthenticationRetry,
        bool expectedRetry)
    {
        LlmException failure = forceAuthenticationRetry
            ? new AuthenticationException("auth", isRetryable: true)
            : new RateLimitException("rate", isRetryable: false);
        RetryProbe llm = new(
            attempt => attempt == 1
                ? ValueTask.FromException<LlmResponse>(failure)
                : new ValueTask<LlmResponse>(new LlmResponse("ok")),
            ImmediateRetries(maxRetries: 1));

        if (expectedRetry)
        {
            Assert.Equal("ok", (await llm.CompleteAsync([])).Content);
            Assert.Equal(2, llm.CallCount);
        }
        else
        {
            Assert.Same(
                failure,
                await Assert.ThrowsAnyAsync<LlmException>(
                    () => llm.CompleteAsync([]).AsTask()));
            Assert.Equal(1, llm.CallCount);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Provider_IsRetryable_override_controls_foreign_exceptions(
        bool retryable)
    {
        IOException failure = new("transport");
        ProviderRetryProbe llm = new(
            retryable,
            attempt => attempt == 1
                ? ValueTask.FromException<LlmResponse>(failure)
                : new ValueTask<LlmResponse>(new LlmResponse("ok")));

        if (retryable)
        {
            Assert.Equal("ok", (await llm.CompleteAsync([])).Content);
            Assert.Equal(2, llm.CallCount);
        }
        else
        {
            Assert.Same(
                failure,
                await Assert.ThrowsAsync<IOException>(
                    () => llm.CompleteAsync([]).AsTask()));
            Assert.Equal(1, llm.CallCount);
        }
    }

    [Theory]
    [InlineData(LlmFailureKind.RateLimit, 1)]
    [InlineData(LlmFailureKind.Server, 2)]
    [InlineData(LlmFailureKind.Connection, 0)]
    public async Task RetryPolicy_enforces_per_failure_kind_caps(
        LlmFailureKind kind,
        int limit)
    {
        LlmException failure = Failure(kind);
        RetryProbe llm = new(
            _ => ValueTask.FromException<LlmResponse>(failure),
            ImmediateRetries(
                maxRetries: 4,
                limits: new Dictionary<LlmFailureKind, int> { [kind] = limit }));

        await Assert.ThrowsAnyAsync<LlmException>(
            () => llm.CompleteAsync([]).AsTask());

        Assert.Equal(limit + 1, llm.CallCount);
    }

    [Theory]
    [InlineData(100, 250, true)]
    [InlineData(251, 250, false)]
    public async Task RetryAfter_obeys_the_configured_cap(
        int retryAfterMilliseconds,
        int capMilliseconds,
        bool succeedsAfterRetry)
    {
        RateLimitException failure = new(
            "rate",
            retryAfter: TimeSpan.FromMilliseconds(retryAfterMilliseconds));
        RetryProbe llm = new(
            attempt => attempt == 1
                ? ValueTask.FromException<LlmResponse>(failure)
                : new ValueTask<LlmResponse>(new LlmResponse("ok")),
            new RetryPolicy(
                maxRetries: 1,
                minimumDelay: TimeSpan.Zero,
                maximumDelay: TimeSpan.Zero,
                retryAfterMaximum: TimeSpan.FromMilliseconds(capMilliseconds),
                positiveJitterFraction: 0));

        if (succeedsAfterRetry)
        {
            await llm.CompleteAsync([]);
            Assert.Equal(2, llm.CallCount);
        }
        else
        {
            Assert.Same(
                failure,
                await Assert.ThrowsAsync<RateLimitException>(
                    () => llm.CompleteAsync([]).AsTask()));
            Assert.Equal(1, llm.CallCount);
        }
    }

    [Fact]
    public async Task AgentLoop_emits_LlmQueryRetry_before_retrying()
    {
        RateLimitException failure = new("slow", retryAfter: TimeSpan.Zero);
        RetryProbe llm = new(
            attempt => attempt == 1
                ? ValueTask.FromException<LlmResponse>(failure)
                : new ValueTask<LlmResponse>(new LlmResponse("return 7;")),
            ImmediateRetries(maxRetries: 1));
        Jaz.Configure(TestValues.Config(llm, new ProbeRepl(new Return(7))));
        ObservingHook observer = new();

        Assert.Equal(7, await Jaz.InvokeAsync(new InvokeRequest(), observer));

        LlmQueryRetry retry = Assert.Single(observer.Events.OfType<LlmQueryRetry>());
        Assert.Same(failure, retry.Exception);
        Assert.Equal(LlmFailureKind.RateLimit, retry.FailureKind);
        Assert.Equal(2, retry.Attempt);
        Assert.Equal(TimeSpan.Zero, retry.Delay);
        Assert.Equal(0, retry.Iteration);
    }

    [Fact]
    public async Task Caller_cancellation_is_not_retried_or_wrapped()
    {
        RetryProbe llm = new(
            async (_, token) =>
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
                return new LlmResponse("unreachable");
            },
            ImmediateRetries(maxRetries: 5));
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => llm.CompleteAsync([], cancellation.Token).AsTask());

        Assert.Equal(0, llm.CallCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Unknown_cost_remains_unknown_without_synthetic_pricing(
        bool canReportCost)
    {
        MockLlm llm = new(
            [new LlmResponse("answer", costUsd: null)],
            new ModelInfo("probe", CanReportCost: canReportCost));

        LlmResponse response = await llm.CompleteAsync([]);

        Assert.Null(response.CostUsd);
        Assert.Equal(canReportCost, llm.ModelInfo.CanReportCost);
    }

    private static RetryPolicy ImmediateRetries(
        int maxRetries,
        IReadOnlyDictionary<LlmFailureKind, int>? limits = null) =>
        new(
            maxRetries,
            TimeSpan.Zero,
            TimeSpan.Zero,
            TimeSpan.Zero,
            positiveJitterFraction: 0,
            limits);

    private static LlmException Failure(LlmFailureKind kind) =>
        kind switch
        {
            LlmFailureKind.RateLimit => new RateLimitException("rate"),
            LlmFailureKind.Server => new ServerException("server"),
            LlmFailureKind.Connection => new ApiConnectionException("connection"),
            LlmFailureKind.ResponseValidation =>
                new ApiResponseValidationException("validation"),
            LlmFailureKind.Authentication => new AuthenticationException("auth"),
            LlmFailureKind.BadRequest => new BadRequestException("bad request"),
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
}

internal sealed class RetryProbe : LlmBase
{
    private readonly Func<int, CancellationToken, ValueTask<LlmResponse>> _send;
    private int _callCount;

    public RetryProbe(
        Func<int, ValueTask<LlmResponse>> send,
        RetryPolicy policy)
        : this((attempt, _) => send(attempt), policy)
    {
    }

    public RetryProbe(
        Func<int, CancellationToken, ValueTask<LlmResponse>> send,
        RetryPolicy policy)
        : base(new ModelInfo("retry-probe"), policy)
    {
        _send = send ?? throw new ArgumentNullException(nameof(send));
    }

    public int CallCount => Volatile.Read(ref _callCount);

    protected override ValueTask<LlmResponse> SendAsync(
        IReadOnlyList<JazMessage> messages,
        CancellationToken cancellationToken) =>
        _send(Interlocked.Increment(ref _callCount), cancellationToken);
}

internal sealed class ProviderRetryProbe : LlmBase
{
    private readonly bool _retryable;
    private readonly Func<int, ValueTask<LlmResponse>> _send;
    private int _callCount;

    public ProviderRetryProbe(
        bool retryable,
        Func<int, ValueTask<LlmResponse>> send)
        : base(
            new ModelInfo("provider-retry"),
            new RetryPolicy(
                maxRetries: 1,
                minimumDelay: TimeSpan.Zero,
                maximumDelay: TimeSpan.Zero,
                positiveJitterFraction: 0))
    {
        _retryable = retryable;
        _send = send;
    }

    public int CallCount => Volatile.Read(ref _callCount);

    protected override ValueTask<LlmResponse> SendAsync(
        IReadOnlyList<JazMessage> messages,
        CancellationToken cancellationToken) =>
        _send(Interlocked.Increment(ref _callCount));

    protected override bool IsRetryable(Exception exception) =>
        _retryable && exception is IOException;
}
