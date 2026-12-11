namespace Jaz;

internal sealed class VsCodeLmBridgeLlm : LlmBase
{
    private readonly Func<LmCompleteParams, CancellationToken, Task<LmCompleteResult>> _completeAsync;
    private readonly Func<string?> _currentRequestId;

    public VsCodeLmBridgeLlm(
        string model,
        Func<LmCompleteParams, CancellationToken, Task<LmCompleteResult>> completeAsync,
        Func<string?>? currentRequestId = null,
        RetryPolicy? retryPolicy = null)
        : base(
            new ModelInfo(string.IsNullOrWhiteSpace(model) ? "auto" : model, CanReportCost: false),
            retryPolicy ?? new RetryPolicy(maxRetries: 2, minimumDelay: TimeSpan.FromMilliseconds(200)))
    {
        _completeAsync = completeAsync ?? throw new ArgumentNullException(nameof(completeAsync));
        _currentRequestId = currentRequestId ?? (static () => null);
    }

    protected override async ValueTask<LlmResponse> SendAsync(
        IReadOnlyList<JazMessage> messages,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        TraceMessage[] wireMessages = messages
            .Select(static message => new TraceMessage(
                message.Role switch
                {
                    MessageRole.System => "system",
                    MessageRole.Assistant => "assistant",
                    _ => "user"
                },
                message.Content ?? string.Empty,
                message.Provenance.ToString().ToLowerInvariant()))
            .ToArray();

        LmCompleteParams request = new(
            ModelInfo.Name,
            _currentRequestId(),
            wireMessages);

        try
        {
            LmCompleteResult result = await _completeAsync(request, cancellationToken)
                .ConfigureAwait(false);
            return new LlmResponse(
                result.Content,
                result.PromptTokens,
                result.CompletionTokens,
                result.CachedTokens,
                result.CostUsd);
        }
        catch (OperationCanceledException exception)
        {
            throw new RequestAbortedException(
                "The VS Code language model request was cancelled.",
                innerException: exception);
        }
    }

    internal static Exception MapHostError(StdioError error) =>
        error.Code.ToLowerInvariant() switch
        {
            "cancelled" or "request_aborted" => new RequestAbortedException(error.Message),
            "rate_limit" => new RateLimitException(error.Message),
            "quota_exceeded" => new QuotaExceededException(error.Message),
            "authentication" => new AuthenticationException(error.Message),
            "permission_denied" => new PermissionDeniedException(error.Message),
            "not_found" => new NotFoundException(error.Message),
            "context_window_exceeded" => new ContextWindowExceededException(error.Message),
            "content_policy" => new ContentPolicyViolationException(error.Message),
            "bad_request" => new BadRequestException(error.Message),
            "timeout" => new ApiTimeoutException(error.Message),
            "overloaded" => new OverloadedException(error.Message),
            "connection" => new ApiConnectionException(error.Message),
            "server" => new ServerException(error.Message),
            _ => new BadRequestException(error.Message, isRetryable: false)
        };
}
