using System.Net.Http.Headers;
using System.Text.Json;
using Azure.Core;
using Azure.Identity;

namespace Jaz;

public sealed class AzureFoundryLlm : LlmBase, IDisposable
{
    private readonly FoundryEndpoint _endpoint;
    private readonly string _model;
    private readonly string? _reasoningEffort;
    private readonly double? _temperature;
    private readonly double? _topP;
    private readonly int? _maxCompletionTokens;
    private readonly TimeSpan _timeout;
    private readonly TokenCredential? _credential;
    private readonly string? _apiKey;
    private readonly Func<string, string, string?> _credentialLookup;
    private readonly Lazy<TokenCredential> _defaultCredential;
    private readonly HttpClient _httpClient;
    private int _disposed;

    public AzureFoundryLlm(AzureFoundryOptions options)
        : base(CreateModelInfo(options), GetRetryPolicy(options))
    {
        ArgumentNullException.ThrowIfNull(options);
        ValidateOptions(options);

        _endpoint = FoundryEndpoint.Normalize(
            options.Endpoint,
            options.Deployment,
            options.ApiVersion);
        _model = options.Model;
        _reasoningEffort = options.ReasoningEffort;
        _temperature = options.Temperature;
        _topP = options.TopP;
        _maxCompletionTokens = options.MaxCompletionTokens;
        _timeout = options.Timeout;
        _credential = options.Credential;
        _apiKey = options.ApiKey;
        _credentialLookup = options.CredentialLookup ?? ResolveCredential;
        _defaultCredential = new Lazy<TokenCredential>(
            static () => new DefaultAzureCredential(),
            LazyThreadSafetyMode.ExecutionAndPublication);

        if (options.HttpClient is not null)
        {
            _httpClient = options.HttpClient;
        }
        else if (options.HttpMessageHandler is not null)
        {
            _httpClient = new HttpClient(options.HttpMessageHandler)
            {
                Timeout = Timeout.InfiniteTimeSpan
            };
        }
        else
        {
            _httpClient = new HttpClient
            {
                Timeout = Timeout.InfiniteTimeSpan
            };
        }

        _httpClient.Timeout = Timeout.InfiniteTimeSpan;
        _httpClient.DefaultRequestHeaders.Authorization = null;
        _httpClient.DefaultRequestHeaders.Remove("api-key");
    }

    public AzureFoundryLlm(
        Uri endpoint,
        string model = "gpt-5-mini",
        string? deployment = null,
        TokenCredential? credential = null,
        string? apiKey = null,
        string apiVersion = "2024-10-21",
        RetryPolicy? retryPolicy = null,
        TimeSpan? timeout = null,
        string? reasoningEffort = null,
        double? temperature = null,
        double? topP = null,
        int? maxCompletionTokens = null,
        HttpClient? httpClient = null,
        HttpMessageHandler? httpMessageHandler = null,
        Func<string, string, string?>? credentialLookup = null)
        : this(new AzureFoundryOptions(endpoint)
        {
            Model = model,
            Deployment = deployment,
            Credential = credential,
            ApiKey = apiKey,
            ApiVersion = apiVersion,
            RetryPolicy = retryPolicy,
            Timeout = timeout ?? TimeSpan.FromSeconds(120),
            ReasoningEffort = reasoningEffort,
            Temperature = temperature,
            TopP = topP,
            MaxCompletionTokens = maxCompletionTokens,
            HttpClient = httpClient,
            HttpMessageHandler = httpMessageHandler,
            CredentialLookup = credentialLookup
        })
    {
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _httpClient.Dispose();
    }

    public override string ToString() => "<AzureFoundryLlm: redacted>";

    protected override async ValueTask<LlmResponse> SendAsync(
        IReadOnlyList<JazMessage> messages,
        CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(
            Volatile.Read(ref _disposed) != 0,
            this);
        cancellationToken.ThrowIfCancellationRequested();

        using CancellationTokenSource requestTimeout =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        requestTimeout.CancelAfter(_timeout);

        try
        {
            return await SendCoreAsync(messages, requestTimeout.Token, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ApiTimeoutException(
                "The Foundry request timed out.",
                isRetryable: true);
        }
        catch (HttpRequestException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new ApiConnectionException(
                "The Foundry request could not connect to the service.",
                isRetryable: true);
        }
    }

    private async ValueTask<LlmResponse> SendCoreAsync(
        IReadOnlyList<JazMessage> messages,
        CancellationToken requestCancellationToken,
        CancellationToken callerCancellationToken)
    {
        FoundryChatRequest payload = CreateRequest(messages);
        byte[] requestBody = JsonSerializer.SerializeToUtf8Bytes(
            payload,
            FoundryJsonContext.Default.FoundryChatRequest);

        using HttpRequestMessage request = new(HttpMethod.Post, _endpoint.CompletionUri);
        request.Headers.Accept.Add(
            new MediaTypeWithQualityHeaderValue("application/json"));
        request.Content = new ByteArrayContent(requestBody);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");

        FoundryAuthContext auth = await ApplyAuthenticationAsync(
                request,
                requestCancellationToken)
            .ConfigureAwait(false);
        callerCancellationToken.ThrowIfCancellationRequested();

        using HttpResponseMessage response = await _httpClient.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                requestCancellationToken)
            .ConfigureAwait(false);
        byte[] responseBody = await response.Content.ReadAsByteArrayAsync(
                requestCancellationToken)
            .ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            throw FoundryHttpErrors.Create(response, responseBody, auth);
        }

        return FoundryResponses.Parse(response, responseBody, auth);
    }

    private FoundryChatRequest CreateRequest(IReadOnlyList<JazMessage> messages)
    {
        FoundryChatMessage[] requestMessages = new FoundryChatMessage[messages.Count];
        for (int index = 0; index < messages.Count; index++)
        {
            requestMessages[index] = new FoundryChatMessage
            {
                Role = GetRole(messages[index].Role),
                Content = messages[index].Content
            };
        }

        return new FoundryChatRequest
        {
            Messages = requestMessages,
            Model = _endpoint.IncludesModel ? _model : null,
            Stream = false,
            ReasoningEffort = _reasoningEffort,
            Temperature = _temperature,
            TopP = _topP,
            MaxCompletionTokens = _maxCompletionTokens
        };
    }

    private async ValueTask<FoundryAuthContext> ApplyAuthenticationAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        if (_credential is not null)
        {
            return await ApplyBearerAsync(request, _credential, cancellationToken)
                .ConfigureAwait(false);
        }

        if (_apiKey is not null)
        {
            return ApplyApiKey(request, _apiKey);
        }

        string? apiKey = Environment.GetEnvironmentVariable("AZURE_AI_FOUNDRY_API_KEY");
        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            return ApplyApiKey(request, apiKey);
        }

        apiKey = Environment.GetEnvironmentVariable("AZURE_OPENAI_API_KEY");
        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            return ApplyApiKey(request, apiKey);
        }

        apiKey = _credentialLookup("foundry", "api_key");
        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            return ApplyApiKey(request, apiKey);
        }

        TokenCredential defaultCredential;
        try
        {
            defaultCredential = _defaultCredential.Value;
        }
        catch (Exception exception) when (
            exception is AuthenticationFailedException or CredentialUnavailableException)
        {
            throw CreateAuthenticationException();
        }

        return await ApplyBearerAsync(
                request,
                defaultCredential,
                cancellationToken)
            .ConfigureAwait(false);
    }

    private async ValueTask<FoundryAuthContext> ApplyBearerAsync(
        HttpRequestMessage request,
        TokenCredential credential,
        CancellationToken cancellationToken)
    {
        string token;
        try
        {
            AccessToken accessToken = await credential.GetTokenAsync(
                    new TokenRequestContext([_endpoint.TokenScope]),
                    cancellationToken)
                .ConfigureAwait(false);
            token = accessToken.Token;
        }
        catch (Exception exception) when (
            exception is AuthenticationFailedException or CredentialUnavailableException)
        {
            throw CreateAuthenticationException();
        }

        if (!IsValidBearerToken(token))
        {
            throw new AuthenticationException(
                "The Foundry credential returned an invalid bearer token.",
                isRetryable: false);
        }

        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return FoundryAuthContext.ForBearerToken(token);
    }

    private static FoundryAuthContext ApplyApiKey(
        HttpRequestMessage request,
        string apiKey)
    {
        if (!IsValidApiKey(apiKey) ||
            !request.Headers.TryAddWithoutValidation("api-key", apiKey))
        {
            throw new AuthenticationException(
                "The Foundry API key is invalid.",
                isRetryable: false);
        }

        return FoundryAuthContext.ForApiKey(apiKey);
    }

    private static bool IsValidBearerToken(string? token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return false;
        }

        foreach (char character in token)
        {
            if (!char.IsAsciiLetterOrDigit(character) &&
                character is not ('-' or '.' or '_' or '~' or '+' or '/' or '='))
            {
                return false;
            }
        }

        return true;
    }

    private static AuthenticationException CreateAuthenticationException() =>
        new("The Foundry request could not be authenticated.", isRetryable: false);

    private static bool IsValidApiKey(string apiKey)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return false;
        }

        foreach (char character in apiKey)
        {
            if (char.IsControl(character))
            {
                return false;
            }
        }

        return true;
    }

    private static string GetRole(MessageRole role) =>
        role switch
        {
            MessageRole.System => "system",
            MessageRole.User => "user",
            MessageRole.Assistant => "assistant",
            MessageRole.Developer => "developer",
            MessageRole.Tool => "tool",
            _ => throw new ArgumentOutOfRangeException(nameof(role), role, "Unknown message role.")
        };

    private static ModelInfo CreateModelInfo(AzureFoundryOptions? options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.Model);
        return new ModelInfo(options.Model);
    }

    private static RetryPolicy GetRetryPolicy(AzureFoundryOptions? options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options.RetryPolicy ?? new RetryPolicy();
    }

    private static void ValidateOptions(AzureFoundryOptions options)
    {
        if (options.HttpClient is not null && options.HttpMessageHandler is not null)
        {
            throw new ArgumentException(
                "HttpClient and HttpMessageHandler cannot both be configured.",
                nameof(options));
        }

        if (options.Timeout <= TimeSpan.Zero ||
            options.Timeout == Timeout.InfiniteTimeSpan)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                "The Foundry timeout must be positive and finite.");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(options.ApiVersion);
        if (options.Deployment is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(options.Deployment);
        }

        if (options.ApiKey is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(options.ApiKey);
        }

        if (options.ReasoningEffort is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(options.ReasoningEffort);
        }

        if (options.Temperature is double temperature &&
            (!double.IsFinite(temperature) || temperature is < 0 or > 2))
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                "Temperature must be a finite value between 0 and 2.");
        }

        if (options.TopP is double topP &&
            (!double.IsFinite(topP) || topP is < 0 or > 1))
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                "TopP must be a finite value between 0 and 1.");
        }

        if (options.MaxCompletionTokens is int maxCompletionTokens &&
            maxCompletionTokens <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                "MaxCompletionTokens must be greater than zero.");
        }
    }

    private static string? ResolveCredential(string provider, string name) =>
        JazCredentials.Resolve(provider, name);
}
