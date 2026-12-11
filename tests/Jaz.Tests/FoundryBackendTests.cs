using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Azure.Core;
using Xunit;

namespace Jaz.Tests;

public sealed class FoundryBackendTests
{
    public static TheoryData<string, string?, string, string, string> Endpoints => new()
    {
        {
            "https://host/api/projects/project?tenant=one",
            null,
            "Project",
            "/api/projects/project/openai/v1/chat/completions",
            "tenant=one"
        },
        {
            "https://host/openai/v1?feature=a",
            null,
            "OpenAiV1",
            "/openai/v1/chat/completions",
            "feature=a"
        },
        {
            "https://host/models?api-version=custom&trace=1",
            null,
            "Models",
            "/models/chat/completions",
            "api-version=custom&trace=1"
        },
        {
            "https://host",
            "demo",
            "AzureOpenAiDeployment",
            "/openai/deployments/demo/chat/completions",
            "api-version=2024-10-21"
        },
        {
            "https://host/openai/deployments/demo/chat/completions?api-version=explicit",
            null,
            "AzureOpenAiDeployment",
            "/openai/deployments/demo/chat/completions",
            "api-version=explicit"
        }
    };

    [Theory]
    [MemberData(nameof(Endpoints))]
    public void Endpoint_normalization_supports_all_routes_without_losing_query(
        string endpoint,
        string? deployment,
        string route,
        string path,
        string query)
    {
        FoundryEndpoint normalized = FoundryEndpoint.Normalize(
            new Uri(endpoint),
            deployment,
            "2024-10-21");

        Assert.Equal(route, normalized.Route.ToString());
        Assert.Equal(path, normalized.CompletionUri.AbsolutePath);
        Assert.Equal(query, normalized.CompletionUri.Query.TrimStart('?'));
    }

    [Theory]
    [InlineData("https://host")]
    [InlineData("http://example.com/openai/v1")]
    [InlineData("ftp://host/openai/v1")]
    [InlineData("https://host/openai/v1/models")]
    [InlineData("https://user@host/openai/v1")]
    [InlineData("https://host/openai/v1#fragment")]
    public void Endpoint_normalization_rejects_bare_mixed_and_non_loopback_inputs(
        string endpoint)
    {
        Assert.Throws<ArgumentException>(
            () => FoundryEndpoint.Normalize(
                new Uri(endpoint),
                deployment: null,
                "2024-10-21"));
    }

    [Theory]
    [InlineData("https://host/api/projects/p", null, "https://ai.azure.com/.default")]
    [InlineData("https://host/openai/v1", null, "https://ai.azure.com/.default")]
    [InlineData("http://127.0.0.1/models", null, "https://ai.azure.com/.default")]
    [InlineData("http://localhost", "deployment", "https://cognitiveservices.azure.com/.default")]
    public void Credential_token_scope_matches_endpoint_route(
        string endpoint,
        string? deployment,
        string expectedScope)
    {
        FoundryEndpoint normalized = FoundryEndpoint.Normalize(
            new Uri(endpoint),
            deployment,
            "2024-10-21");

        Assert.Equal(expectedScope, normalized.TokenScope);
    }

    [Theory]
    [InlineData("credential")]
    [InlineData("api-key")]
    [InlineData("foundry-environment")]
    [InlineData("openai-environment")]
    [InlineData("stored")]
    public async Task Authentication_precedence_sends_exactly_one_header(string source)
    {
        using EnvironmentVariableScope environment = new(
            ("AZURE_AI_FOUNDRY_API_KEY",
                source is "credential" or "api-key" or "foundry-environment"
                    ? "foundry-secret"
                    : null),
            ("AZURE_OPENAI_API_KEY",
                source is "credential" or "api-key"
                    or "foundry-environment"
                    or "openai-environment"
                    ? "openai-secret"
                    : null));
        RecordingFoundryHandler handler = new(Success);
        FakeTokenCredential credential = new("explicit-token");
        string? explicitKey = source is "credential" or "api-key"
            ? "explicit-key"
            : null;
        TokenCredential? explicitCredential = source == "credential"
            ? credential
            : null;
        AzureFoundryLlm llm = new(new AzureFoundryOptions(
            new Uri("https://host/openai/v1"))
        {
            Credential = explicitCredential,
            ApiKey = explicitKey,
            CredentialLookup = (_, _) => "stored-key",
            HttpMessageHandler = handler,
            RetryPolicy = NoRetries()
        });

        await llm.CompleteAsync([new JazMessage(MessageRole.User, "hello")]);

        RecordedRequest request = Assert.Single(handler.Requests);
        Assert.Equal(source == "credential", request.Authorization is not null);
        Assert.Equal(source != "credential", request.ApiKey is not null);
        Assert.Equal(
            source switch
            {
                "credential" => "Bearer explicit-token",
                "api-key" => "explicit-key",
                "foundry-environment" => "foundry-secret",
                "openai-environment" => "openai-secret",
                "stored" => "stored-key",
                _ => throw new ArgumentOutOfRangeException(nameof(source))
            },
            request.Authorization ?? request.ApiKey);
        if (source == "credential")
        {
            Assert.Equal(
                [FoundryEndpoint.FoundryTokenScope],
                credential.Scopes);
        }
    }

    [Fact]
    public async Task Default_credential_is_the_last_authentication_arm()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using TestDirectory directory = TestDirectory.Create();
        string cli = directory.File("az");
        File.WriteAllText(
            cli,
            """
            #!/bin/sh
            printf '{"accessToken":"default-token","expiresOn":"2099-01-01 00:00:00.000000","subscription":"fake","tenant":"fake","tokenType":"Bearer"}'
            """);
        File.SetUnixFileMode(
            cli,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        using EnvironmentVariableScope environment = new(
            ("AZURE_AI_FOUNDRY_API_KEY", null),
            ("AZURE_OPENAI_API_KEY", null),
            ("AZURE_TOKEN_CREDENTIALS", "AzureCliCredential"),
            ("PATH", directory.Path),
            ("AZURE_TENANT_ID", null),
            ("AZURE_CLIENT_ID", null),
            ("AZURE_CLIENT_SECRET", null));
        RecordingFoundryHandler handler = new(Success);
        AzureFoundryLlm llm = new(new AzureFoundryOptions(
            new Uri("https://host/openai/v1"))
        {
            CredentialLookup = (_, _) => null,
            HttpMessageHandler = handler,
            RetryPolicy = NoRetries(),
            Timeout = TimeSpan.FromSeconds(5)
        });

        await llm.CompleteAsync([new JazMessage(MessageRole.User, "hello")]);

        Assert.Equal(
            "Bearer default-token",
            Assert.Single(handler.Requests).Authorization);
    }

    [Fact]
    public async Task Authentication_values_are_redacted_from_provider_errors_and_logs()
    {
        RecordingFoundryHandler handler = new(_ => Response(
            HttpStatusCode.BadRequest,
            """{"error":{"message":"key explicit-key token Bearer explicit-token","code":"bad"}}"""));
        AzureFoundryLlm llm = new(new AzureFoundryOptions(
            new Uri("https://host/openai/v1"))
        {
            ApiKey = "explicit-key",
            HttpMessageHandler = handler,
            RetryPolicy = NoRetries()
        });

        BadRequestException error = await Assert.ThrowsAsync<BadRequestException>(
            () => llm.CompleteAsync(
                [new JazMessage(MessageRole.User, "hello")]).AsTask());

        Assert.DoesNotContain("explicit-key", error.BodyText, StringComparison.Ordinal);
        Assert.DoesNotContain("explicit-token", error.BodyText, StringComparison.Ordinal);
        Assert.Contains("[REDACTED]", error.BodyText, StringComparison.Ordinal);
        Assert.Equal("<AzureFoundryLlm: redacted>", llm.ToString());
    }

    [Fact]
    public void Foundry_source_generated_DTO_serialization_round_trips_request()
    {
        FoundryChatRequest source = new()
        {
            Messages =
            [
                new FoundryChatMessage
                {
                    Role = "user",
                    Content = "hello"
                }
            ],
            Model = "model",
            Stream = false,
            ReasoningEffort = "high",
            Temperature = 0.5,
            TopP = 0.8,
            MaxCompletionTokens = 123
        };

        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(
            source,
            FoundryJsonContext.Default.FoundryChatRequest);
        FoundryChatRequest roundTrip = JsonSerializer.Deserialize(
                bytes,
                FoundryJsonContext.Default.FoundryChatRequest)
            ?? throw new InvalidOperationException("Missing request.");

        Assert.Equal("model", roundTrip.Model);
        Assert.Equal("hello", roundTrip.Messages[0].Content);
        Assert.Equal("high", roundTrip.ReasoningEffort);
        Assert.Equal(0.5, roundTrip.Temperature);
        Assert.Equal(0.8, roundTrip.TopP);
        Assert.Equal(123, roundTrip.MaxCompletionTokens);
    }

    [Fact]
    public async Task Request_serialization_maps_messages_sampling_and_model()
    {
        RecordingFoundryHandler handler = new(Success);
        AzureFoundryLlm llm = new(new AzureFoundryOptions(
            new Uri("https://host/openai/v1?trace=one"))
        {
            Model = "configured-model",
            ApiKey = "key",
            ReasoningEffort = "medium",
            Temperature = 0.4,
            TopP = 0.9,
            MaxCompletionTokens = 77,
            HttpMessageHandler = handler,
            RetryPolicy = NoRetries()
        });

        await llm.CompleteAsync(
        [
            new JazMessage(MessageRole.System, "system"),
            new JazMessage(MessageRole.User, "user"),
            new JazMessage(MessageRole.Assistant, "assistant")
        ]);

        RecordedRequest request = Assert.Single(handler.Requests);
        Assert.Equal("trace=one", request.Uri.Query.TrimStart('?'));
        using JsonDocument body = JsonDocument.Parse(request.Body);
        JsonElement root = body.RootElement;
        Assert.Equal("configured-model", root.GetProperty("model").GetString());
        Assert.False(root.GetProperty("stream").GetBoolean());
        Assert.Equal("medium", root.GetProperty("reasoning_effort").GetString());
        Assert.Equal(0.4, root.GetProperty("temperature").GetDouble());
        Assert.Equal(0.9, root.GetProperty("top_p").GetDouble());
        Assert.Equal(77, root.GetProperty("max_completion_tokens").GetInt32());
        Assert.Equal("system", root.GetProperty("messages")[0].GetProperty("role").GetString());
        Assert.Equal("assistant", root.GetProperty("messages")[2].GetProperty("role").GetString());
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public async Task Usage_token_mapping_supports_all_provider_variants(
        bool useInputOutput,
        bool usePromptDetails,
        bool useCachedPrompt)
    {
        string usage = useInputOutput
            ? "\"input_tokens\":4,\"output_tokens\":5"
            : "\"prompt_tokens\":4,\"completion_tokens\":5";
        string cache = usePromptDetails
            ? "\"prompt_tokens_details\":{\"cached_tokens\":2}"
            : useCachedPrompt
                ? "\"cached_prompt_tokens\":2"
                : "\"cached_tokens\":2";
        string json =
            "{\"choices\":[{\"finish_reason\":\"stop\",\"message\":{\"content\":\"answer\"}}]," +
            "\"usage\":{" + usage + "," + cache +
            ",\"completion_tokens_details\":{\"reasoning_tokens\":3}}}";
        RecordingFoundryHandler handler = new(_ => Response(HttpStatusCode.OK, json));
        AzureFoundryLlm llm = CreateLlm(handler);

        LlmResponse response = await llm.CompleteAsync([]);

        Assert.Equal(4, response.PromptTokens);
        Assert.Equal(5, response.CompletionTokens);
        Assert.Equal(2, response.CachedTokens);
        Assert.Equal(3, response.Extra["reasoning_tokens"].GetInt32());
        Assert.Equal("stop", response.Extra["finish_reason"].GetString());
        Assert.NotNull(response.RawResponse);
    }

    [Theory]
    [InlineData("""{"choices":[]}""")]
    [InlineData("""{"choices":[{"message":{"content":"x","tool_calls":[{"id":"1"}]}}]}""")]
    [InlineData("""{"choices":[{"message":{"refusal":"no"}}]}""")]
    [InlineData("""{"choices":[{"message":{}}]}""")]
    [InlineData("""{"choices":[{}]}""")]
    [InlineData("""{"choices": "wrong"}""")]
    [InlineData("not-json")]
    public async Task Invalid_success_payloads_are_response_validation_failures(string body)
    {
        RecordingFoundryHandler handler = new(_ => Response(
            HttpStatusCode.OK,
            body));
        AzureFoundryLlm llm = CreateLlm(handler);

        await Assert.ThrowsAsync<ApiResponseValidationException>(
            () => llm.CompleteAsync([]).AsTask());
    }

    [Theory]
    [InlineData(401, "bad", "AuthenticationException")]
    [InlineData(403, "bad", "PermissionDeniedException")]
    [InlineData(404, "bad", "NotFoundException")]
    [InlineData(408, "bad", "ServerException")]
    [InlineData(409, "bad", "ServerException")]
    [InlineData(413, "bad", "ContextWindowExceededException")]
    [InlineData(429, "rate_limit", "RateLimitException")]
    [InlineData(429, "insufficient_quota", "QuotaExceededException")]
    [InlineData(402, "billing", "QuotaExceededException")]
    [InlineData(529, "busy", "OverloadedException")]
    [InlineData(500, "internal", "ServerException")]
    [InlineData(400, "context_length_exceeded", "ContextWindowExceededException")]
    [InlineData(400, "content_policy", "ContentPolicyViolationException")]
    [InlineData(400, "unsupported_parameter", "UnsupportedParamsException")]
    [InlineData(422, "ordinary", "BadRequestException")]
    public async Task HTTP_status_and_error_code_map_to_taxonomy(
        int status,
        string code,
        string expectedType)
    {
        RecordingFoundryHandler handler = new(_ => Response(
            (HttpStatusCode)status,
            "{\"error\":{\"message\":\"failed\",\"code\":\"" + code + "\"}}"));
        AzureFoundryLlm llm = CreateLlm(handler);

        LlmException error = await Assert.ThrowsAnyAsync<LlmException>(
            () => llm.CompleteAsync([]).AsTask());

        Assert.Equal(expectedType, error.GetType().Name);
    }

    [Theory]
    [InlineData("Retry-After", "2", 2000, null)]
    [InlineData("Retry-After-Ms", "350", 350, null)]
    [InlineData("x-ms-retry-after-ms", "400", 400, null)]
    [InlineData("x-should-retry", "false", 0, false)]
    [InlineData("x-should-retry", "true", 0, true)]
    public async Task Retry_headers_set_delay_and_provider_verdict(
        string header,
        string value,
        int expectedMilliseconds,
        bool? expectedRetry)
    {
        RecordingFoundryHandler handler = new(_ =>
        {
            HttpResponseMessage response = Response(
                HttpStatusCode.TooManyRequests,
                """{"error":{"message":"rate","code":"rate_limit"}}""");
            response.Headers.TryAddWithoutValidation(header, value);
            return response;
        });
        AzureFoundryLlm llm = CreateLlm(handler);

        RateLimitException error = await Assert.ThrowsAsync<RateLimitException>(
            () => llm.CompleteAsync([]).AsTask());

        Assert.Equal(
            expectedMilliseconds,
            (int)(error.RetryAfter?.TotalMilliseconds ?? 0));
        Assert.Equal(expectedRetry ?? true, error.IsRetryable);
    }

    [Fact]
    public async Task Payment_required_with_retry_header_is_rate_limited()
    {
        RecordingFoundryHandler handler = new(_ =>
        {
            HttpResponseMessage response = Response(
                HttpStatusCode.PaymentRequired,
                """{"error":{"message":"retry","code":"billing"}}""");
            response.Headers.RetryAfter =
                new RetryConditionHeaderValue(TimeSpan.FromSeconds(1));
            return response;
        });
        AzureFoundryLlm llm = CreateLlm(handler);

        RateLimitException error = await Assert.ThrowsAsync<RateLimitException>(
            () => llm.CompleteAsync([]).AsTask());

        Assert.Equal(TimeSpan.FromSeconds(1), error.RetryAfter);
    }

    private static AzureFoundryLlm CreateLlm(RecordingFoundryHandler handler) =>
        new(new AzureFoundryOptions(new Uri("https://host/openai/v1"))
        {
            ApiKey = "key",
            HttpMessageHandler = handler,
            RetryPolicy = NoRetries()
        });

    private static RetryPolicy NoRetries() => new(maxRetries: 0);

    private static HttpResponseMessage Success(HttpRequestMessage _) =>
        Response(
            HttpStatusCode.OK,
            """{"choices":[{"finish_reason":"stop","message":{"content":"ok"}}],"usage":{}}""");

    private static HttpResponseMessage Response(
        HttpStatusCode status,
        string body) =>
        new(status)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
}

internal sealed class FakeTokenCredential(string token) : TokenCredential
{
    public IReadOnlyList<string> Scopes => _scopes;

    private readonly List<string> _scopes = [];

    public override AccessToken GetToken(
        TokenRequestContext requestContext,
        CancellationToken cancellationToken)
    {
        _scopes.AddRange(requestContext.Scopes);
        return new AccessToken(token, DateTimeOffset.UtcNow.AddMinutes(5));
    }

    public override ValueTask<AccessToken> GetTokenAsync(
        TokenRequestContext requestContext,
        CancellationToken cancellationToken)
    {
        _scopes.AddRange(requestContext.Scopes);
        return ValueTask.FromResult(
            new AccessToken(token, DateTimeOffset.UtcNow.AddMinutes(5)));
    }
}

internal sealed record RecordedRequest(
    Uri Uri,
    string Body,
    string? Authorization,
    string? ApiKey);

internal sealed class RecordingFoundryHandler : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, HttpResponseMessage> _response;

    public RecordingFoundryHandler(
        Func<HttpRequestMessage, HttpResponseMessage> response) =>
        _response = response ?? throw new ArgumentNullException(nameof(response));

    public List<RecordedRequest> Requests { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string body = request.Content is null
            ? string.Empty
            : await request.Content.ReadAsStringAsync(cancellationToken);
        Requests.Add(new RecordedRequest(
            request.RequestUri ?? throw new InvalidOperationException("Missing URI."),
            body,
            request.Headers.Authorization?.ToString(),
            request.Headers.TryGetValues("api-key", out IEnumerable<string>? values)
                ? string.Join(", ", values)
                : null));
        return _response(request);
    }
}
