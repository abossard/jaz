using Azure.Core;

namespace Jaz;

public sealed class AzureFoundryOptions
{
    private Uri? _endpoint;

    public AzureFoundryOptions()
    {
    }

    public AzureFoundryOptions(Uri endpoint)
    {
        Endpoint = endpoint ?? throw new ArgumentNullException(nameof(endpoint));
    }

    public string Model { get; init; } = "gpt-5-mini";

    public Uri Endpoint
    {
        get => _endpoint ?? throw new InvalidOperationException("The Foundry endpoint is required.");
        init => _endpoint = value ?? throw new ArgumentNullException(nameof(value));
    }

    public string? Deployment { get; init; }

    public TokenCredential? Credential { get; init; }

    public string? ApiKey { get; init; }

    public string ApiVersion { get; init; } = "2024-10-21";

    public RetryPolicy? RetryPolicy { get; init; }

    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(120);

    public string? ReasoningEffort { get; init; }

    public double? Temperature { get; init; }

    public double? TopP { get; init; }

    public int? MaxCompletionTokens { get; init; }

    public HttpClient? HttpClient { get; init; }

    public HttpMessageHandler? HttpMessageHandler { get; init; }

    public Func<string, string, string?>? CredentialLookup { get; init; }

    public override string ToString() => "<AzureFoundryOptions: redacted>";
}
