using System.Text.Json;
using Microsoft.Copilot;
using Microsoft.Copilot.Rpc;
using Xunit;

namespace Jaz.Tests;

public sealed class CopilotBackendTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Message_mapping_is_verbatim_for_one_user_turn_and_role_flattened_for_many(
        bool multiple)
    {
        IReadOnlyList<JazMessage> messages = multiple
            ?
            [
                new JazMessage(MessageRole.System, "system"),
                new JazMessage(MessageRole.User, "question"),
                new JazMessage(MessageRole.Assistant, "draft"),
                new JazMessage(MessageRole.Tool, "observation")
            ]
            :
            [
                new JazMessage(MessageRole.System, "system"),
                new JazMessage(MessageRole.User, "question")
            ];

        CopilotConversation conversation = CopilotMessageMapper.Map(messages);

        Assert.Equal("system", conversation.SystemText);
        Assert.Equal(multiple, conversation.Flattened);
        Assert.Equal(
            multiple
                ? "[[user]]\nquestion\n\n[[assistant]]\ndraft\n\n[[tool]]\nobservation"
                : "question",
            conversation.Prompt);
    }

    [Fact]
    public async Task Fresh_and_reused_responses_trim_transcript_leaks()
    {
        FakeCopilotRuntime runtime = new(
            new FakeCopilotPlan(new CopilotAssistantMessage(
                "fresh answer\n[[assistant]]\nleaked")),
            new FakeCopilotPlan(new CopilotAssistantMessage("first")),
            new FakeCopilotPlan(new CopilotAssistantMessage(
                "second\nassistant<current_datetime>leaked")));
        GitHubCopilotLlm fresh = CreateLlm(runtime);

        LlmResponse freshResult = await fresh.CompleteAsync(
        [
            new JazMessage(MessageRole.User, "u"),
            new JazMessage(MessageRole.Assistant, "a"),
            new JazMessage(MessageRole.User, "u2")
        ]);
        Assert.Equal("fresh answer", freshResult.Content);
        Assert.True(freshResult.Extra["trimmed_chars"].GetInt32() > 0);

        FakeCopilotRuntime reusedRuntime = new(
            new FakeCopilotPlan(new CopilotAssistantMessage("first")),
            new FakeCopilotPlan(new CopilotAssistantMessage(
                "second\nassistant<current_datetime>leaked")));
        GitHubCopilotLlm reused = CreateLlm(reusedRuntime, reuseSession: true);
        await reused.CompleteAsync([new JazMessage(MessageRole.User, "first")]);
        LlmResponse reusedResult = await reused.CompleteAsync(
        [
            new JazMessage(MessageRole.User, "first"),
            new JazMessage(MessageRole.Assistant, "first"),
            new JazMessage(MessageRole.User, "second")
        ]);

        Assert.Equal("second", reusedResult.Content);
        Assert.True(reusedResult.Extra["trimmed_chars"].GetInt32() > 0);
    }

    [Fact]
    public async Task ReuseSession_extends_only_an_exact_prefix()
    {
        FakeCopilotRuntime runtime = new(
            new FakeCopilotPlan(new CopilotAssistantMessage("answer one")),
            new FakeCopilotPlan(new CopilotAssistantMessage("answer two")));
        GitHubCopilotLlm llm = CreateLlm(runtime, reuseSession: true);

        await llm.CompleteAsync([new JazMessage(MessageRole.User, "one")]);
        await llm.CompleteAsync(
        [
            new JazMessage(MessageRole.User, "one"),
            new JazMessage(MessageRole.Assistant, "answer one"),
            new JazMessage(MessageRole.User, "two")
        ]);

        Assert.Equal(1, runtime.SessionCreationCount);
        FakeCopilotSession session = Assert.Single(runtime.Sessions);
        Assert.Equal(["one", "two"], session.Prompts);
    }

    [Fact]
    public async Task ReuseSession_rebuilds_when_transcript_prefix_diverges()
    {
        FakeCopilotRuntime runtime = new(
            new FakeCopilotPlan(new CopilotAssistantMessage("answer one")),
            new FakeCopilotPlan(new CopilotAssistantMessage("answer two")));
        GitHubCopilotLlm llm = CreateLlm(runtime, reuseSession: true);

        await llm.CompleteAsync([new JazMessage(MessageRole.User, "one")]);
        await llm.CompleteAsync(
        [
            new JazMessage(MessageRole.User, "one"),
            new JazMessage(MessageRole.Assistant, "edited"),
            new JazMessage(MessageRole.User, "two")
        ]);

        Assert.Equal(2, runtime.SessionCreationCount);
        Assert.Equal(1, runtime.Sessions[0].DisposeCount);
        Assert.Equal(
            "[[user]]\none\n\n[[assistant]]\nedited\n\n[[user]]\ntwo",
            Assert.Single(runtime.Sessions[1].Prompts));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReuseSession_rebuilds_after_trim_or_session_error(bool error)
    {
        FakeCopilotPlan firstPlan = error
            ? new FakeCopilotPlan(
                null,
                new CopilotSessionError("failed", StatusCode: 429, ErrorType: "rate_limit"))
            : new FakeCopilotPlan(new CopilotAssistantMessage(
                "answer\n<current_datetime>leak"));
        FakeCopilotRuntime runtime = new(
            firstPlan,
            new FakeCopilotPlan(new CopilotAssistantMessage("retry")));
        GitHubCopilotLlm llm = CreateLlm(runtime, reuseSession: true);

        if (error)
        {
            await Assert.ThrowsAsync<RateLimitException>(
                () => llm.CompleteAsync(
                    [new JazMessage(MessageRole.User, "first")]).AsTask());
        }
        else
        {
            await llm.CompleteAsync([new JazMessage(MessageRole.User, "first")]);
        }

        LlmResponse response = await llm.CompleteAsync(
        [
            new JazMessage(MessageRole.User, "first")
        ]);

        Assert.Equal("retry", response.Content);
        Assert.True(response.Extra["session_restarted"].GetBoolean());
        Assert.Equal(2, runtime.SessionCreationCount);
    }

    [Fact]
    public async Task Usage_and_AI_credit_events_are_summed()
    {
        FakeCopilotRuntime runtime = new(
            new FakeCopilotPlan(
                new CopilotAssistantMessage("answer"),
                new CopilotAssistantUsage(
                    InputTokens: 2,
                    OutputTokens: 3,
                    CacheReadTokens: 1,
                    CacheWriteTokens: 4,
                    ReasoningTokens: 5,
                    TotalNanoAiu: 500_000_000,
                    AiCreditsComplete: true,
                    Model: "model-a"),
                new CopilotAssistantUsage(
                    InputTokens: 7,
                    OutputTokens: 11,
                    CacheReadTokens: 13,
                    TotalNanoAiu: 1_000_000_000,
                    AiCreditsComplete: true,
                    FinishReason: "stop",
                    Model: "model-b")));
        GitHubCopilotLlm llm = CreateLlm(runtime);

        LlmResponse response = await llm.CompleteAsync(
            [new JazMessage(MessageRole.User, "question")]);

        Assert.Equal(9, response.PromptTokens);
        Assert.Equal(14, response.CompletionTokens);
        Assert.Equal(14, response.CachedTokens);
        Assert.Equal(0.015m, response.CostUsd);
        Assert.Equal(4, response.Extra["cache_creation_input_tokens"].GetInt32());
        Assert.Equal(5, response.Extra["reasoning_tokens"].GetInt32());
        Assert.Equal(2, response.Extra["copilot_model_calls"].GetInt32());
        Assert.Equal("model-b", response.Extra["copilot_model"].GetString());
        Assert.Equal(1.5m, response.Extra["copilot_ai_credits"].GetDecimal());
    }

    [Fact]
    public async Task Unknown_AI_credit_completion_never_creates_a_cost()
    {
        FakeCopilotRuntime runtime = new(
            new FakeCopilotPlan(
                new CopilotAssistantMessage("answer"),
                new CopilotAssistantUsage(
                    TotalNanoAiu: 1_000_000_000,
                    AiCreditsComplete: false)));
        GitHubCopilotLlm llm = CreateLlm(runtime);

        LlmResponse response = await llm.CompleteAsync(
            [new JazMessage(MessageRole.User, "question")]);

        Assert.Null(response.CostUsd);
        Assert.False(response.Extra.ContainsKey("copilot_ai_credits"));
    }

    [Fact]
    public async Task AssistantTurnRetry_suppresses_provider_resend()
    {
        FakeCopilotRuntime runtime = new(
            new FakeCopilotPlan(
                null,
                new CopilotAssistantTurnRetry("rate_limit"),
                new CopilotSessionError(
                    "again",
                    StatusCode: 429,
                    ErrorType: "rate_limit")));
        GitHubCopilotLlm llm = CreateLlm(runtime, retryPolicy: new RetryPolicy(maxRetries: 2));

        RateLimitException error = await Assert.ThrowsAsync<RateLimitException>(
            () => llm.CompleteAsync(
                [new JazMessage(MessageRole.User, "question")]).AsTask());

        Assert.False(error.IsRetryable);
        Assert.Equal(1, runtime.PlannedCalls);
    }

    [Fact]
    public async Task Unrequested_tool_call_is_aborted_as_response_validation_error()
    {
        FakeCopilotRuntime runtime = new(
            new FakeCopilotPlan(new CopilotAssistantMessage(
                Content: null,
                ToolRequests: ["filesystem", "terminal"])));
        GitHubCopilotLlm llm = CreateLlm(runtime);

        ApiResponseValidationException error =
            await Assert.ThrowsAsync<ApiResponseValidationException>(
                () => llm.CompleteAsync(
                    [new JazMessage(MessageRole.User, "question")]).AsTask());

        Assert.Contains("filesystem, terminal", error.Message, StringComparison.Ordinal);
        Assert.Equal(1, Assert.Single(runtime.Sessions).AbortCount);
    }

    [Theory]
    [InlineData("context-code", "ContextWindowExceededException")]
    [InlineData("policy", "ContentPolicyViolationException")]
    [InlineData("quota-code", "QuotaExceededException")]
    [InlineData("model-missing", "NotFoundException")]
    [InlineData("redirect", "NotFoundException")]
    [InlineData("auth", "AuthenticationException")]
    [InlineData("payment", "QuotaExceededException")]
    [InlineData("permission", "PermissionDeniedException")]
    [InlineData("timeout", "ServerException")]
    [InlineData("conflict", "ServerException")]
    [InlineData("too-large", "ContextWindowExceededException")]
    [InlineData("rate", "RateLimitException")]
    [InlineData("overloaded", "OverloadedException")]
    [InlineData("internal", "InternalServerException")]
    [InlineData("bad", "BadRequestException")]
    [InlineData("auth-type", "AuthenticationException")]
    [InlineData("authorization-type", "PermissionDeniedException")]
    [InlineData("quota-type", "QuotaExceededException")]
    [InlineData("rate-type", "RateLimitException")]
    [InlineData("sign-in", "AuthenticationException")]
    [InlineData("switch-account", "PermissionDeniedException")]
    [InlineData("unknown", "ServerException")]
    public void Session_error_taxonomy_maps_every_error_class(
        string scenario,
        string expectedType)
    {
        CopilotSessionError sessionError = scenario switch
        {
            "context-code" => new("too long", ErrorCode: "context_length_exceeded"),
            "policy" => new("blocked", ErrorCode: "content_filter", PolicyBlocked: true),
            "quota-code" => new("quota", ErrorCode: "ai_credit_soft_cap_exhausted"),
            "model-missing" => new("missing", ErrorCode: "model_not_found"),
            "redirect" => new("redirect", StatusCode: 302),
            "auth" => new("auth", StatusCode: 401),
            "payment" => new("pay", StatusCode: 402),
            "permission" => new("deny", StatusCode: 403),
            "timeout" => new("timeout", StatusCode: 408),
            "conflict" => new("conflict", StatusCode: 409),
            "too-large" => new("large", StatusCode: 413),
            "rate" => new("rate", StatusCode: 429),
            "overloaded" => new("busy", StatusCode: 529),
            "internal" => new("server", StatusCode: 500),
            "bad" => new("bad", StatusCode: 422),
            "auth-type" => new("auth", ErrorType: "authentication"),
            "authorization-type" => new("deny", ErrorType: "authorization"),
            "quota-type" => new("quota", ErrorType: "quota"),
            "rate-type" => new("rate", ErrorType: "rate_limit"),
            "sign-in" => new("auth", Remediation: "sign_in"),
            "switch-account" => new("deny", Remediation: "switch_account"),
            _ => new("unknown")
        };

        LlmException mapped = CopilotExceptionMapper.Map(
            sessionError,
            sessionHasHistory: false,
            runtimeResent: false);

        Assert.Equal(expectedType, mapped.GetType().Name);
        Assert.Equal(sessionError.ProviderCallId ?? sessionError.ServiceRequestId, mapped.RequestId);
    }

    [Fact]
    public async Task ListModelsAsync_delegates_and_dispose_is_idempotent()
    {
        IReadOnlyList<Model> models = Array.Empty<Model>();
        FakeCopilotRuntime runtime = new(models);
        GitHubCopilotLlm llm = CreateLlm(runtime);

        Assert.Same(models, await llm.ListModelsAsync());
        await llm.DisposeAsync();
        await llm.DisposeAsync();

        Assert.Equal(1, runtime.StartCount);
        Assert.Equal(1, runtime.DisposeCount);
    }

    private static GitHubCopilotLlm CreateLlm(
        FakeCopilotRuntime runtime,
        bool reuseSession = false,
        RetryPolicy? retryPolicy = null) =>
        new(
            new GitHubCopilotOptions
            {
                Model = "test-model",
                ReuseSession = reuseSession,
                RetryPolicy = retryPolicy ?? new RetryPolicy(maxRetries: 0)
            },
            runtime);
}

internal sealed record FakeCopilotPlan(
    CopilotAssistantMessage? Response,
    params CopilotSessionEvent[] Events);

internal sealed class FakeCopilotRuntime : ICopilotRuntimeAdapter
{
    private readonly Queue<FakeCopilotPlan> _plans;
    private readonly IReadOnlyList<Model> _models;

    public FakeCopilotRuntime(params FakeCopilotPlan[] plans)
        : this(plans, Array.Empty<Model>())
    {
    }

    public FakeCopilotRuntime(IReadOnlyList<Model> models)
        : this([], models)
    {
    }

    private FakeCopilotRuntime(
        IReadOnlyList<FakeCopilotPlan> plans,
        IReadOnlyList<Model> models)
    {
        _plans = new Queue<FakeCopilotPlan>(plans);
        _models = models;
    }

    public List<FakeCopilotSession> Sessions { get; } = [];

    public int StartCount { get; private set; }

    public int DisposeCount { get; private set; }

    public int SessionCreationCount => Sessions.Count;

    public int PlannedCalls { get; private set; }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        StartCount++;
        return Task.CompletedTask;
    }

    public Task<ICopilotSessionAdapter> CreateSessionAsync(
        CreateSessionOptions options,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        FakeCopilotSession session = new(this, options);
        Sessions.Add(session);
        return Task.FromResult<ICopilotSessionAdapter>(session);
    }

    public Task<IReadOnlyList<Model>> ListModelsAsync(
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(_models);
    }

    public bool IsTransportFailure(Exception exception) => false;

    public ValueTask DisposeAsync()
    {
        DisposeCount++;
        return ValueTask.CompletedTask;
    }

    public FakeCopilotPlan DequeuePlan()
    {
        PlannedCalls++;
        return _plans.Dequeue();
    }
}

internal sealed class FakeCopilotSession(
    FakeCopilotRuntime runtime,
    CreateSessionOptions options) : ICopilotSessionAdapter
{
    private Action<CopilotSessionEvent>? _handler;

    public CreateSessionOptions Options { get; } = options;

    public List<string> Prompts { get; } = [];

    public int AbortCount { get; private set; }

    public int DisposeCount { get; private set; }

    public IDisposable Subscribe(Action<CopilotSessionEvent> handler)
    {
        _handler = handler;
        return new Subscription(this);
    }

    public Task<CopilotAssistantMessage?> SendAndWaitAsync(
        string prompt,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Prompts.Add(prompt);
        FakeCopilotPlan plan = runtime.DequeuePlan();
        foreach (CopilotSessionEvent @event in plan.Events)
        {
            _handler?.Invoke(@event);
        }

        return Task.FromResult(plan.Response);
    }

    public Task AbortAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        AbortCount++;
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        DisposeCount++;
        return ValueTask.CompletedTask;
    }

    private sealed class Subscription(FakeCopilotSession owner) : IDisposable
    {
        public void Dispose()
        {
            if (owner._handler is not null)
            {
                owner._handler = null;
            }
        }
    }
}
