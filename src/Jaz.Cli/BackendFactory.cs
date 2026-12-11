namespace Jaz;

internal static class BackendFactory
{
    public static ILlm CreateLlm(CliOptions options) => Create(options);

    public static ILlm Create(CliOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options.Backend.ToLowerInvariant() switch
        {
            "copilot" => CreateCopilot(options),
            "foundry" => CreateFoundry(options),
            "mock" => CreateMock(options),
            _ => throw new CliUsageException(
                $"Unknown backend '{options.Backend}'. Expected copilot, foundry, or mock.")
        };
    }

    public static GitHubCopilotLlm CreateCopilot(CliOptions options)
    {
        if (options.ApiKey is not null)
        {
            throw new CliUsageException("--api-key is not valid for the copilot backend.");
        }

        if (options.Endpoint is not null)
        {
            throw new CliUsageException("--endpoint is not valid for the copilot backend.");
        }

        return new GitHubCopilotLlm(options.EffectiveModel);
    }

    public static ILlm CreateFoundry(CliOptions options)
    {
        if (options.Endpoint is null)
        {
            return new MissingEndpointLlm(options.EffectiveModel);
        }

        return new AzureFoundryLlm(
            options.Endpoint,
            options.EffectiveModel,
            apiKey: options.ApiKey);
    }

    public static MockLlm CreateMock(CliOptions options)
    {
        if (options.ApiKey is not null)
        {
            throw new CliUsageException("--api-key is valid only for the foundry backend.");
        }

        if (options.Endpoint is not null)
        {
            throw new CliUsageException("--endpoint is valid only for the foundry backend.");
        }

        MockReplResponder responder = new();
        return new MockLlm(
            responder.CompleteAsync,
            new ModelInfo(options.Model ?? "mock", null, true));
    }

    public static async ValueTask DisposeAsync(ILlm? llm)
    {
        if (llm is IAsyncDisposable asyncDisposable)
        {
            await asyncDisposable.DisposeAsync().ConfigureAwait(false);
        }
        else if (llm is IDisposable disposable)
        {
            disposable.Dispose();
        }
    }

    private sealed class MissingEndpointLlm(string model) : ILlm
    {
        public ModelInfo ModelInfo { get; } = new(model, null, true);

        public ValueTask<LlmResponse> CompleteAsync(
            IReadOnlyList<JazMessage> messages,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new InvalidOperationException(
                "The Foundry endpoint is not configured. Use --endpoint or /endpoint.");
        }
    }
}
