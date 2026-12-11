using System.Collections.Concurrent;
using System.IO.Pipelines;
using System.Text;
using System.Text.Json;
using Xunit;

namespace Jaz.Tests;

public sealed class StdioHostTests
{
    [Theory]
    [InlineData(new[] { "--serve-stdio", "--backend", "mock" }, "mock", true)]
    [InlineData(new[] { "--serve-stdio", "--backend", "vscode-lm", "--model", "gpt-5" }, "vscode-lm", true)]
    [InlineData(new[] { "--serve-stdio", "--max-iterations", "5" }, "copilot", true)]
    public void OptionParser_parses_serve_stdio_options(
        string[] args,
        string expectedBackend,
        bool expectedServeStdio)
    {
        CliOptions options = OptionParser.Parse(args);

        Assert.Equal(expectedServeStdio, options.ServeStdio);
        Assert.Equal(expectedBackend, options.Backend);
    }

    public static TheoryData<string[]> InvalidServeStdioArgs => new()
    {
        new[] { "--serve-stdio", "-c", "1+1" },
        new[] { "--serve-stdio", "script.jaz" },
        new[] { "--backend", "vscode-lm" }
    };

    [Theory]
    [MemberData(nameof(InvalidServeStdioArgs))]
    public void OptionParser_rejects_invalid_serve_stdio_combinations(string[] args)
    {
        Assert.Throws<CliUsageException>(() => OptionParser.Parse(args));
    }

    [Theory]
    [InlineData("Authorization: Bearer super_secret_token_123456", "super_secret_token_123456")]
    [InlineData("""{"authorization":"Bearer abcdefghijklmnop","api-key":"my-foundry-key-9876"}""", "my-foundry-key-9876")]
    [InlineData("token=sk-proj-1234567890abcdef1234", "sk-proj-1234567890abcdef1234")]
    [InlineData("ghp_1234567890abcdef1234567890abcdef", "ghp_1234567890abcdef1234567890abcdef")]
    public void SecretRedactor_strips_credentials_and_headers(string input, string forbidden)
    {
        string redacted = SecretRedactor.RedactRequired(input, ["custom-configured-secret"]);

        Assert.DoesNotContain(forbidden, redacted, StringComparison.Ordinal);
        Assert.Contains(SecretRedactor.Replacement, redacted, StringComparison.Ordinal);
    }

    [Fact]
    public async Task StdioHost_round_trips_core_lifecycle_and_preserves_cyclic_safe_vars()
    {
        await using StdioHarness harness = new(new CliOptions { ServeStdio = true, Backend = "mock" });

        JsonElement init = await harness.RequestAsync("req-init", "initialize");
        Assert.Equal("1.0", init.GetProperty("protocolVersion").GetString());
        Assert.Equal("mock", init.GetProperty("backend").GetString());
        Assert.Contains("vscode_lm_bridge", init.GetProperty("capabilities").EnumerateArray().Select(e => e.GetString()));

        JsonElement exec1 = await harness.RequestAsync("req-cs-1", "execute_csharp",
            new ExecuteCSharpParams(
                """
                var x = 40;
                Console.WriteLine("printed:" + x);
                return x + 2;
                """),
            StdioJsonContext.Default.ExecuteCSharpParams);
        Assert.True(exec1.GetProperty("succeeded").GetBoolean());
        Assert.Equal("printed:40\n", exec1.GetProperty("stdout").GetString()!.Replace("\r\n", "\n"));
        Assert.Equal("42", exec1.GetProperty("value").GetString());
        Assert.Equal("int", exec1.GetProperty("typeName").GetString());

        JsonElement execCycle = await harness.RequestAsync("req-cs-cycle", "execute_csharp",
            new ExecuteCSharpParams(
                """
                var cyclicList = new List<object>();
                cyclicList.Add(cyclicList);
                var cyclicDict = new Dictionary<string, object>();
                cyclicDict["self"] = cyclicDict;
                """),
            StdioJsonContext.Default.ExecuteCSharpParams);
        Assert.True(execCycle.GetProperty("succeeded").GetBoolean());

        JsonElement vars = await harness.RequestAsync("req-vars", "list_vars");
        Dictionary<string, string> varMap = vars.GetProperty("variables")
            .EnumerateArray()
            .ToDictionary(
                static item => item.GetProperty("name").GetString()!,
                static item => item.GetProperty("preview").GetString()!,
                StringComparer.Ordinal);
        Assert.Equal("40", varMap["x"]);
        Assert.Contains("[...]", varMap["cyclicList"], StringComparison.Ordinal);
        Assert.Contains("{...}", varMap["cyclicDict"], StringComparison.Ordinal);

        JsonElement inspected = await harness.RequestAsync("req-inspect", "inspect_var",
            new InspectVarParams("cyclicList"),
            StdioJsonContext.Default.InspectVarParams);
        Assert.Contains("[...]", inspected.GetProperty("value").GetString()!, StringComparison.Ordinal);

        JsonElement configured = await harness.RequestAsync("req-cfg", "configure",
            new ConfigureParams(Backend: "mock", Model: "mock-v2", MaxIterations: 4),
            StdioJsonContext.Default.ConfigureParams);
        Assert.Equal("mock-v2", configured.GetProperty("model").GetString());
        Assert.Equal(4, configured.GetProperty("maxIterations").GetInt32());

        JsonElement cleared = await harness.RequestAsync("req-clear", "clear_conversation");
        Assert.True(cleared.GetProperty("cleared").GetBoolean());
        Assert.True(cleared.GetProperty("preservedVarCount").GetInt32() >= 3);

        JsonElement agent = await harness.RequestAsync("req-agent", "invoke_agent",
            new InvokeAgentParams("Compute 6 * 7", Target: "answer", ReturnType: "int"),
            StdioJsonContext.Default.InvokeAgentParams);
        Assert.Equal("completed", agent.GetProperty("outcome").GetString());
        Assert.Equal("42", agent.GetProperty("value").GetString());
        Assert.Equal("answer", agent.GetProperty("target").GetString());

        JsonElement models = await harness.RequestAsync("req-models", "list_models");
        Assert.Equal("mock", models.GetProperty("backend").GetString());
        Assert.NotEmpty(models.GetProperty("models").EnumerateArray().ToArray());

        Assert.Contains(harness.Events, e => e.Span == "repl_user" && e.RequestId == "req-cs-1");

        JsonElement shutdown = await harness.RequestAsync("req-stop", "shutdown");
        Assert.True(shutdown.GetProperty("shuttingDown").GetBoolean());
        Assert.Equal(0, await harness.WaitForExitAsync());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("{}")]
    [InlineData("""{"requestId":null}""")]
    [InlineData("""{"requestId":""}""")]
    [InlineData("""{"requestId":"   "}""")]
    [InlineData("""{"requestId":42}""")]
    public async Task StdioHost_rejects_malformed_cancel_and_keeps_serving(string? rawParameters)
    {
        await using StdioHarness harness = new(new CliOptions { ServeStdio = true, Backend = "mock" });

        JsonElement error = await harness.RequestErrorAsync(
            "req-bad-cancel",
            "cancel",
            rawParameters);
        Assert.Equal("invalid_params", error.GetProperty("code").GetString());

        JsonElement subsequent = await harness.RequestAsync(
            "req-after-cancel",
            "execute_csharp",
            new ExecuteCSharpParams("return 40 + 2;"),
            StdioJsonContext.Default.ExecuteCSharpParams);
        Assert.True(subsequent.GetProperty("succeeded").GetBoolean());
        Assert.Equal("42", subsequent.GetProperty("value").GetString());

        await harness.ShutdownAsync();
    }

    [Fact]
    public async Task StdioHost_clear_conversation_removes_agent_bindings_and_preserves_user_state()
    {
        await using StdioHarness harness = new(new CliOptions { ServeStdio = true, Backend = "mock" });

        JsonElement assigned = await harness.RequestAsync(
            "req-user-var",
            "execute_csharp",
            new ExecuteCSharpParams("var u = 7;"),
            StdioJsonContext.Default.ExecuteCSharpParams);
        Assert.True(assigned.GetProperty("succeeded").GetBoolean());

        JsonElement first = await harness.RequestAsync(
            "req-first-agent",
            "invoke_agent",
            new InvokeAgentParams("first secret prompt"),
            StdioJsonContext.Default.InvokeAgentParams);
        Assert.Equal("completed", first.GetProperty("outcome").GetString());

        JsonElement cleared = await harness.RequestAsync("req-clear-agent", "clear_conversation");
        Assert.True(cleared.GetProperty("cleared").GetBoolean());
        Assert.Equal(1, cleared.GetProperty("preservedVarCount").GetInt32());

        JsonElement underscore = await harness.RequestAsync(
            "req-underscore-after-clear",
            "execute_csharp",
            new ExecuteCSharpParams("return _;"),
            StdioJsonContext.Default.ExecuteCSharpParams);
        Assert.True(underscore.GetProperty("succeeded").GetBoolean());
        Assert.Equal("null", underscore.GetProperty("value").GetString());

        JsonElement prompt = await harness.RequestAsync(
            "req-prompt-after-clear",
            "execute_csharp",
            new ExecuteCSharpParams("return prompt;"),
            StdioJsonContext.Default.ExecuteCSharpParams);
        Assert.False(prompt.GetProperty("succeeded").GetBoolean());
        Assert.Contains("not defined", prompt.GetProperty("error").GetString(), StringComparison.Ordinal);

        JsonElement history = await harness.RequestAsync(
            "req-history-after-clear",
            "execute_csharp",
            new ExecuteCSharpParams("return __history__.Count;"),
            StdioJsonContext.Default.ExecuteCSharpParams);
        Assert.True(history.GetProperty("succeeded").GetBoolean());
        Assert.Equal("0", history.GetProperty("value").GetString());

        JsonElement userVariable = await harness.RequestAsync(
            "req-user-var-after-clear",
            "inspect_var",
            new InspectVarParams("u"),
            StdioJsonContext.Default.InspectVarParams);
        Assert.Equal("7", userVariable.GetProperty("value").GetString());

        JsonElement second = await harness.RequestAsync(
            "req-second-agent",
            "invoke_agent",
            new InvokeAgentParams("Compute 40 + 2", ReturnType: "int"),
            StdioJsonContext.Default.InvokeAgentParams);
        Assert.Equal("completed", second.GetProperty("outcome").GetString());
        Assert.Equal("42", second.GetProperty("value").GetString());

        await harness.ShutdownAsync();
    }

    [Fact]
    public async Task StdioHost_reset_vars_clears_all_user_variables_and_history_without_restart()
    {
        await using StdioHarness harness = new(new CliOptions { ServeStdio = true, Backend = "mock" });

        _ = await harness.RequestAsync(
            "req-set-vars",
            "execute_csharp",
            new ExecuteCSharpParams("var alpha = 10; var beta = \"hello\"; return alpha;"),
            StdioJsonContext.Default.ExecuteCSharpParams);

        _ = await harness.RequestAsync(
            "req-turn",
            "invoke_agent",
            new InvokeAgentParams("Compute 3 + 4", Target: "gamma", ReturnType: "int"),
            StdioJsonContext.Default.InvokeAgentParams);

        JsonElement reset = await harness.RequestAsync("req-reset", "reset_vars");
        Assert.True(reset.GetProperty("reset").GetBoolean());
        Assert.Equal(3, reset.GetProperty("clearedVarCount").GetInt32());

        JsonElement vars = await harness.RequestAsync("req-list-after-reset", "list_vars");
        Assert.Empty(vars.GetProperty("variables").EnumerateArray().ToArray());

        JsonElement underscore = await harness.RequestAsync(
            "req-underscore-after-reset",
            "execute_csharp",
            new ExecuteCSharpParams("return _;"),
            StdioJsonContext.Default.ExecuteCSharpParams);
        Assert.True(underscore.GetProperty("succeeded").GetBoolean());
        Assert.Equal("null", underscore.GetProperty("value").GetString());

        JsonElement history = await harness.RequestAsync(
            "req-history-after-reset",
            "execute_csharp",
            new ExecuteCSharpParams("return __history__.Count;"),
            StdioJsonContext.Default.ExecuteCSharpParams);
        Assert.True(history.GetProperty("succeeded").GetBoolean());
        Assert.Equal("0", history.GetProperty("value").GetString());

        JsonElement stillAlive = await harness.RequestAsync(
            "req-after-reset",
            "execute_csharp",
            new ExecuteCSharpParams("var fresh = 99; return fresh;"),
            StdioJsonContext.Default.ExecuteCSharpParams);
        Assert.True(stillAlive.GetProperty("succeeded").GetBoolean());
        Assert.Equal("99", stillAlive.GetProperty("value").GetString());

        await harness.ShutdownAsync();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("{}")]
    [InlineData("""{"path":null}""")]
    [InlineData("""{"path":""}""")]
    [InlineData("""{"path":"   "}""")]
    public async Task StdioHost_load_trace_rejects_missing_or_blank_path_with_invalid_params(string? rawParameters)
    {
        await using StdioHarness harness = new(new CliOptions { ServeStdio = true, Backend = "mock" });

        JsonElement error = await harness.RequestErrorAsync("req-bad-trace", "load_trace", rawParameters);
        Assert.Equal("invalid_params", error.GetProperty("code").GetString());

        await harness.ShutdownAsync();
    }

    [Theory]
    [InlineData("mock", "mock-m1")]
    [InlineData("foundry", "gpt-5-mini")]
    [InlineData("vscode-lm", "auto")]
    public async Task StdioHost_list_models_supports_non_copilot_backends(string backend, string model)
    {
        await using StdioHarness harness = new(new CliOptions { ServeStdio = true, Backend = backend, Model = model });

        JsonElement result = await harness.RequestAsync("req-models-non-copilot", "list_models");
        Assert.Equal(backend, result.GetProperty("backend").GetString());
        JsonElement[] models = result.GetProperty("models").EnumerateArray().ToArray();
        Assert.Single(models);
        Assert.Equal(model, models[0].GetProperty("id").GetString());

        await harness.ShutdownAsync();
    }

    [Fact]
    public async Task StdioHost_streams_recursive_and_parallel_gather_events_with_parent_links_and_retries()
    {
        int callIndex = 0;
        RetryableTestLlm scriptedLlm = new(
            (messages, _) =>
            {
                int current = Interlocked.Increment(ref callIndex);
                string combined = string.Join("\n", messages.Select(m => m.Content ?? string.Empty));
                if (current == 1)
                {
                    throw new RateLimitException("temporary 429", retryAfter: TimeSpan.FromMilliseconds(5));
                }

                if (combined.Contains("branch", StringComparison.Ordinal))
                {
                    if (combined.Contains("leaf", StringComparison.Ordinal))
                    {
                        return new ValueTask<LlmResponse>(new LlmResponse("return branch * 10;", 5, 3, 0, 0.001m));
                    }

                    return new ValueTask<LlmResponse>(new LlmResponse(
                        "var leafVal = await ainvoke(branch: branch + 1, leaf: true); return leafVal;",
                        8,
                        4,
                        1,
                        0.002m));
                }

                return new ValueTask<LlmResponse>(new LlmResponse(
                    "var parts = await gather(ainvoke(branch: 2), ainvoke(branch: 3)); return (int)parts[0] + (int)parts[1];",
                    12,
                    8,
                    2,
                    0.005m));
            },
            new ModelInfo("scripted-gather", CanReportCost: true),
            new RetryPolicy(maxRetries: 2, minimumDelay: TimeSpan.FromMilliseconds(5)));

        await using StdioHarness harness = new(
            new CliOptions { ServeStdio = true, Backend = "mock" },
            (_, _) => scriptedLlm);

        JsonElement result = await harness.RequestAsync("req-gather", "invoke_agent",
            new InvokeAgentParams("Run parallel recursive tree"),
            StdioJsonContext.Default.InvokeAgentParams);

        Assert.Equal("completed", result.GetProperty("outcome").GetString());
        Assert.Equal("70", result.GetProperty("value").GetString());
        string rootInvokeId = result.GetProperty("invokeId").GetString()!;

        JazTraceEvent[] events = harness.Events.Where(e => e.RequestId == "req-gather").ToArray();
        Assert.Contains(events, e => e.Span == "llm_query" && e.Stage == "retry" && e.FailureKind == "RateLimit");
        Assert.Contains(events, e => e.Span == "invoke" && e.Stage == "enter" && e.InvokeId == rootInvokeId && e.ParentInvokeId is null);
        Assert.Contains(events, e => e.Span == "invoke" && e.Stage == "exit" && e.InvokeId == rootInvokeId && e.Outcome == "completed");

        JazTraceEvent[] directChildren = events
            .Where(e => e.Span == "invoke" && e.Stage == "enter" && e.ParentInvokeId == rootInvokeId)
            .ToArray();
        Assert.Equal(2, directChildren.Length);

        HashSet<string> directChildIds = directChildren.Select(e => e.InvokeId).ToHashSet(StringComparer.Ordinal);
        JazTraceEvent[] grandChildren = events
            .Where(e => e.Span == "invoke" && e.Stage == "enter" && e.ParentInvokeId is not null && directChildIds.Contains(e.ParentInvokeId))
            .ToArray();
        Assert.Equal(2, grandChildren.Length);
        Assert.All(grandChildren, child => Assert.Equal(3, child.Depth));

        await harness.ShutdownAsync();
    }

    [Fact]
    public async Task StdioHost_sends_live_REPL_variables_on_every_invocation_turn()
    {
        ConcurrentQueue<string> summaries = new();
        MockLlm observingLlm = new(
            (messages, _) =>
            {
                JazMessage caller = messages.Last(message =>
                    message.Role == MessageRole.User &&
                    message.Content?.Contains(
                        "<__jaz_live_repl_variables type=\"string\">",
                        StringComparison.Ordinal) == true);
                summaries.Enqueue(ExtractBlock(
                    caller.Content!,
                    "__jaz_live_repl_variables"));
                return new ValueTask<LlmResponse>(new LlmResponse("""return "done";"""));
            },
            new ModelInfo("observing"));

        await using StdioHarness harness = new(
            new CliOptions { ServeStdio = true, Backend = "mock" },
            (_, _) => observingLlm);

        JsonElement variables = await harness.RequestAsync(
            "req-vars-before",
            "execute_csharp",
            new ExecuteCSharpParams(
                $"var incidentItems = new List<string> {{ \"latency\", \"retry\" }}; " +
                $"var longText = \"{new string('a', 1_000)}\";"),
            StdioJsonContext.Default.ExecuteCSharpParams);
        Assert.True(variables.GetProperty("succeeded").GetBoolean());

        JsonElement first = await harness.RequestAsync(
            "req-vars-first-invoke",
            "invoke_agent",
            new InvokeAgentParams("Answer directly", Target: "firstAnswer"),
            StdioJsonContext.Default.InvokeAgentParams);
        Assert.Equal("completed", first.GetProperty("outcome").GetString());

        JsonElement later = await harness.RequestAsync(
            "req-vars-later-cell",
            "execute_csharp",
            new ExecuteCSharpParams("var laterValue = 9;"),
            StdioJsonContext.Default.ExecuteCSharpParams);
        Assert.True(later.GetProperty("succeeded").GetBoolean());

        JsonElement second = await harness.RequestAsync(
            "req-vars-second-invoke",
            "invoke_agent",
            new InvokeAgentParams("Answer with the later cell in scope"),
            StdioJsonContext.Default.InvokeAgentParams);
        Assert.Equal("completed", second.GetProperty("outcome").GetString());

        Assert.Equal(2, summaries.Count);
        string[] captured = summaries.ToArray();
        Assert.Contains(
            "incidentItems (IEnumerable) = [latency, retry]",
            captured[0],
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "firstAnswer (string)",
            captured[0],
            StringComparison.Ordinal);
        Assert.Contains(
            "laterValue (int) = 9",
            captured[1],
            StringComparison.Ordinal);
        Assert.Contains(
            "firstAnswer (string) = done",
            captured[1],
            StringComparison.Ordinal);
        string longLine = captured[1]
            .Split('\n')
            .Single(static line => line.StartsWith("longText ", StringComparison.Ordinal));
        Assert.True(longLine.Length <= 400);
        Assert.DoesNotContain(
            "prompt (string)",
            captured[1],
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "__history__",
            captured[1],
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "ainvoke ",
            captured[1],
            StringComparison.Ordinal);

        await harness.ShutdownAsync();
    }

    [Fact]
    public async Task StdioHost_limits_recursive_invocations_to_depth_three()
    {
        MockLlm recursiveLlm = new(
            (messages, _) =>
            {
                bool canRecurse = messages.Any(
                    static message =>
                        message.Content?.Contains(
                            "<ainvoke type=\"SubinvokeBinding\">",
                            StringComparison.Ordinal) == true);
                return new ValueTask<LlmResponse>(new LlmResponse(
                    canRecurse
                        ? """return await ainvoke(prompt: "continue");"""
                        : """return "leaf";"""));
            },
            new ModelInfo("recursive"));

        await using StdioHarness harness = new(
            new CliOptions { ServeStdio = true, Backend = "mock" },
            (_, _) => recursiveLlm);

        JsonElement result = await harness.RequestAsync(
            "req-depth-limit",
            "invoke_agent",
            new InvokeAgentParams("Create a recursive chain"),
            StdioJsonContext.Default.InvokeAgentParams);

        Assert.Equal("completed", result.GetProperty("outcome").GetString());
        Assert.Equal("leaf", result.GetProperty("value").GetString());
        JazTraceEvent[] enters = harness.Events
            .Where(static @event =>
                @event.RequestId == "req-depth-limit" &&
                @event.Span == "invoke" &&
                @event.Stage == "enter")
            .ToArray();
        Assert.NotEmpty(enters);
        Assert.All(enters, static @event => Assert.True(@event.Depth <= 3));
        Assert.Contains(enters, static @event => @event.Depth == 3);

        await harness.ShutdownAsync();
    }

    [Fact]
    public async Task StdioHost_cancels_active_invocation_immediately_on_cancel_request()
    {
        TaskCompletionSource startedLlm = new(TaskCreationOptions.RunContinuationsAsynchronously);
        MockLlm blockingLlm = new(
            async (_, ct) =>
            {
                startedLlm.TrySetResult();
                await Task.Delay(TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
                return new LlmResponse("return 1;");
            },
            new ModelInfo("blocking"));

        await using StdioHarness harness = new(
            new CliOptions { ServeStdio = true, Backend = "mock" },
            (_, _) => blockingLlm);

        Task<JsonElement> invokeTask = harness.RequestAsync("req-slow", "invoke_agent",
            new InvokeAgentParams("Take a long time"),
            StdioJsonContext.Default.InvokeAgentParams);

        await startedLlm.Task.WaitAsync(TimeSpan.FromSeconds(5));

        JsonElement cancelResult = await harness.RequestAsync("req-cancel", "cancel",
            new CancelParams("req-slow"),
            StdioJsonContext.Default.CancelParams);
        Assert.True(cancelResult.GetProperty("cancelled").GetBoolean());

        JsonElement invokeResult = await invokeTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("cancelled", invokeResult.GetProperty("outcome").GetString());

        await harness.ShutdownAsync();
    }

    [Fact]
    public async Task StdioHost_redacts_configured_api_key_and_bearer_tokens_in_streamed_events()
    {
        const string secretKey = "foundry-super-secret-xyz987";
        int turn = 0;
        MockLlm leakingLlm = new(
            (_, _) =>
            {
                int current = Interlocked.Increment(ref turn);
                string code = current == 1
                    ? """Console.WriteLine("Authorization: Bearer top_secret_bearer_token_999");"""
                    : $$"""return "leaked={{secretKey}}";""";
                return new ValueTask<LlmResponse>(new LlmResponse(code));
            },
            new ModelInfo("leaker"));

        await using StdioHarness harness = new(
            new CliOptions { ServeStdio = true, Backend = "mock" },
            (_, _) => leakingLlm);

        _ = await harness.RequestAsync("req-cfg-secret", "configure",
            new ConfigureParams(Backend: "foundry", Endpoint: "https://example.test/foundry", ApiKey: secretKey),
            StdioJsonContext.Default.ConfigureParams);

        JsonElement result = await harness.RequestAsync("req-leak", "invoke_agent",
            new InvokeAgentParams($"Use key {secretKey} and Bearer top_secret_bearer_token_999"),
            StdioJsonContext.Default.InvokeAgentParams);

        string serializedAll = string.Join("\n", harness.RawLines);
        Assert.DoesNotContain(secretKey, serializedAll, StringComparison.Ordinal);
        Assert.DoesNotContain("top_secret_bearer_token_999", serializedAll, StringComparison.Ordinal);
        Assert.Contains(SecretRedactor.Replacement, result.GetProperty("value").GetString()!, StringComparison.Ordinal);

        await harness.ShutdownAsync();
    }

    [Fact]
    public async Task StdioHost_bridges_vscode_lm_reverse_requests_end_to_end()
    {
        int reverseCalls = 0;
        await using StdioHarness harness = new(
            new CliOptions { ServeStdio = true, Backend = "vscode-lm", Model = "copilot-gpt-5" },
            hostRequestHandler: req =>
            {
                Interlocked.Increment(ref reverseCalls);
                Assert.Equal("lm_complete", req.Method);
                Assert.Equal("copilot-gpt-5", req.Params?.Model);
                Assert.Equal("req-lm", req.Params?.RequestId);
                Assert.NotEmpty(req.Params?.Messages ?? []);
                return new LmCompleteResult("var n = 21 * 2; return n;", "copilot-gpt-5", 15, 7, 0, null);
            });

        JsonElement result = await harness.RequestAsync("req-lm", "invoke_agent",
            new InvokeAgentParams("Calculate 21 * 2", Target: "doubled", ReturnType: "int"),
            StdioJsonContext.Default.InvokeAgentParams);

        Assert.Equal("completed", result.GetProperty("outcome").GetString());
        Assert.Equal("42", result.GetProperty("value").GetString());
        Assert.Equal(1, reverseCalls);
        Assert.Equal(15, result.GetProperty("promptTokens").GetInt64());
        Assert.Equal(7, result.GetProperty("completionTokens").GetInt64());

        await harness.ShutdownAsync();
    }

    [Theory]
    [InlineData("jsonl")]
    [InlineData("event-jsonl")]
    [InlineData("atif")]
    public async Task StdioHost_load_trace_parses_jsonl_and_atif_into_unified_events(string kind)
    {
        using TestDirectory dir = TestDirectory.Create();
        string path;
        if (kind == "jsonl")
        {
            path = dir.File("session.jsonl");
            using SessionLog log = new(path);
            log.WriteSession("interactive");
            log.Write(new CliSessionRecord
            {
                Type = "invoke",
                InvokeId = "root-1",
                Depth = 1,
                Prompt = "Sum numbers",
                Model = "gpt-5-mini"
            });
            log.Write(new CliSessionRecord
            {
                Type = "step",
                InvokeId = "root-1",
                Iteration = 0,
                Code = "return 6 + 7;",
                ModelResponse = "return 6 + 7;",
                Output = string.Empty,
                Model = "gpt-5-mini",
                PromptTokens = 10,
                CompletionTokens = 5,
                CostUsd = 0.001m
            });
            log.Write(new CliSessionRecord
            {
                Type = "invoke",
                InvokeId = "child-1",
                ParentInvokeId = "root-1",
                Depth = 2,
                Prompt = "Subtask",
                Model = "gpt-5-mini"
            });
            log.Write(new CliSessionRecord
            {
                Type = "invoke_end",
                InvokeId = "child-1",
                Outcome = "completed",
                Value = "7",
                DurationSeconds = 0.12
            });
            log.Write(new CliSessionRecord
            {
                Type = "invoke_end",
                InvokeId = "root-1",
                Outcome = "completed",
                Value = "13",
                DurationSeconds = 0.25
            });
        }
        else if (kind == "event-jsonl")
        {
            path = dir.File("exported-events.jsonl");
            JazTraceEvent[] exported =
            [
                new JazTraceEvent
                {
                    Seq = 1,
                    RequestId = "req-export",
                    InvokeId = "root-1",
                    Depth = 1,
                    Span = "invoke",
                    Stage = "enter",
                    Model = "gpt-5-mini",
                    Prompt = "Sum numbers"
                },
                new JazTraceEvent
                {
                    Seq = 2,
                    RequestId = "req-export",
                    InvokeId = "root-1",
                    Depth = 1,
                    Iteration = 0,
                    Span = "llm_query",
                    Stage = "exit",
                    Model = "gpt-5-mini",
                    PromptTokens = 10,
                    CompletionTokens = 5,
                    ResponseText = "return await ainvoke(value: 7);",
                    Outcome = "completed"
                },
                new JazTraceEvent
                {
                    Seq = 3,
                    RequestId = "req-export",
                    InvokeId = "child-1",
                    ParentInvokeId = "root-1",
                    Depth = 2,
                    Span = "invoke",
                    Stage = "enter",
                    Model = "gpt-5-mini",
                    Prompt = "Subtask"
                },
                new JazTraceEvent
                {
                    Seq = 4,
                    RequestId = "req-export",
                    InvokeId = "child-1",
                    ParentInvokeId = "root-1",
                    Depth = 2,
                    Span = "invoke",
                    Stage = "exit",
                    Outcome = "completed",
                    ReturnValue = "7"
                },
                new JazTraceEvent
                {
                    Seq = 5,
                    RequestId = "req-export",
                    InvokeId = "root-1",
                    Depth = 1,
                    Span = "invoke",
                    Stage = "exit",
                    Outcome = "completed",
                    ReturnValue = "13"
                }
            ];
            await File.WriteAllLinesAsync(
                path,
                exported.Select(static e => JsonSerializer.Serialize(e, StdioJsonContext.Default.JazTraceEvent)));
        }
        else
        {
            path = dir.File("trajectory.json");
            LlmResponse root = new("return await ainvoke(value: 6);", 10, 5, 1, 0.01m);
            LlmResponse child = new("return value + 7;", 8, 4, 0, 0.005m);
            Jaz.Configure(new JazConfig(
                new MockLlm([root, child]),
                new CSharpRepl(new CSharpReplOptions { RejectFinishOnPrintedOutput = false }),
                new CodeOnlyProtocol()));
            TrajectoryRecorder recorder = new(path);
            using (recorder.Activate())
            {
                Assert.Equal(13, await Jaz.InvokeAsync(new InvokeRequest()));
            }
        }

        await using StdioHarness harness = new(new CliOptions { ServeStdio = true, Backend = "mock" });
        JsonElement loaded = await harness.RequestAsync("req-load", "load_trace",
            new LoadTraceParams(path),
            StdioJsonContext.Default.LoadTraceParams);

        string expectedFormat = kind is "jsonl" or "event-jsonl" ? "jsonl" : "atif-v1.7";
        Assert.Equal(expectedFormat, loaded.GetProperty("format").GetString());

        JazTraceEvent[] events = loaded.GetProperty("events")
            .EnumerateArray()
            .Select(static e => e.Deserialize(StdioJsonContext.Default.JazTraceEvent)!)
            .ToArray();

        Assert.Contains(events, e => e.Span == "invoke" && e.Stage == "enter" && e.ParentInvokeId is null);
        Assert.Contains(events, e => e.Span == "invoke" && e.Stage == "enter" && e.ParentInvokeId is not null);
        Assert.Contains(events, e => e.Span == "llm_query" && e.Stage == "exit");
        Assert.Contains(events, e => e.Span == "invoke" && e.Stage == "exit" && e.ReturnValue == "13");

        await harness.ShutdownAsync();
    }

    private static string ExtractBlock(string content, string name)
    {
        string open = "<" + name + " type=\"";
        int typeStart = content.IndexOf(open, StringComparison.Ordinal);
        Assert.True(typeStart >= 0);
        int valueStart = content.IndexOf('>', typeStart) + 1;
        Assert.True(valueStart > 0);
        string close = "</" + name + ">";
        int valueEnd = content.IndexOf(close, valueStart, StringComparison.Ordinal);
        Assert.True(valueEnd >= valueStart);
        return content[valueStart..valueEnd].Trim('\r', '\n');
    }

    private sealed class RetryableTestLlm(
        Func<IReadOnlyList<JazMessage>, CancellationToken, ValueTask<LlmResponse>> send,
        ModelInfo modelInfo,
        RetryPolicy retryPolicy) : LlmBase(modelInfo, retryPolicy)
    {
        protected override ValueTask<LlmResponse> SendAsync(
            IReadOnlyList<JazMessage> messages,
            CancellationToken cancellationToken) =>
            send(messages, cancellationToken);
    }

    private sealed class StdioHarness : IAsyncDisposable
    {
        private readonly Pipe _clientToServer = new();
        private readonly Pipe _serverToClient = new();
        private readonly StdioHostServer _server;
        private readonly Task<int> _serverTask;
        private readonly Task _readerTask;
        private readonly StreamWriter _writer;
        private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonElement>> _responses = new(StringComparer.Ordinal);
        private readonly Func<StdioHostRequest, LmCompleteResult>? _hostRequestHandler;
        private readonly SemaphoreSlim _writeLock = new(1, 1);

        public StdioHarness(
            CliOptions options,
            Func<CliOptions, Func<LmCompleteParams, CancellationToken, Task<LmCompleteResult>>, ILlm>? backendFactory = null,
            Func<StdioHostRequest, LmCompleteResult>? hostRequestHandler = null)
        {
            _hostRequestHandler = hostRequestHandler;
            _server = new StdioHostServer(
                options,
                _clientToServer.Reader.AsStream(),
                _serverToClient.Writer.AsStream(),
                TextWriter.Null,
                backendFactory);
            _writer = new StreamWriter(_clientToServer.Writer.AsStream(), new UTF8Encoding(false), leaveOpen: true)
            {
                AutoFlush = true
            };
            _serverTask = Task.Run(() => _server.ServeAsync());
            _readerTask = Task.Run(ReadOutputLoopAsync);
        }

        public ConcurrentQueue<JazTraceEvent> Events { get; } = new();

        public ConcurrentQueue<string> RawLines { get; } = new();

        public Task<JsonElement> RequestAsync(string id, string method) =>
            SendMessageAsync(new StdioIncomingMessage { Id = id, Method = method }, id);

        public Task<JsonElement> RequestAsync<TParams>(
            string id,
            string method,
            TParams parameters,
            System.Text.Json.Serialization.Metadata.JsonTypeInfo<TParams> typeInfo)
        {
            JsonElement element = JsonSerializer.SerializeToElement(parameters, typeInfo);
            return SendMessageAsync(
                new StdioIncomingMessage { Id = id, Method = method, Params = element },
                id);
        }

        public async Task<JsonElement> RequestErrorAsync(
            string id,
            string method,
            string? rawParameters)
        {
            JsonElement? parameters = null;
            if (rawParameters is not null)
            {
                using JsonDocument document = JsonDocument.Parse(rawParameters);
                parameters = document.RootElement.Clone();
            }

            InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(
                () => SendMessageAsync(
                    new StdioIncomingMessage
                    {
                        Id = id,
                        Method = method,
                        Params = parameters
                    },
                    id));
            using JsonDocument errorDocument = JsonDocument.Parse(exception.Message);
            return errorDocument.RootElement.Clone();
        }

        private async Task<JsonElement> SendMessageAsync(StdioIncomingMessage message, string id)
        {
            TaskCompletionSource<JsonElement> tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _responses[id] = tcs;

            string payload = JsonSerializer.Serialize(message, StdioJsonContext.Default.StdioIncomingMessage);
            await WriteRawLineAsync(payload).ConfigureAwait(false);
            return await tcs.Task.WaitAsync(TimeSpan.FromSeconds(15)).ConfigureAwait(false);
        }

        public async Task ShutdownAsync()
        {
            _ = await RequestAsync("shutdown-" + Guid.NewGuid().ToString("N"), "shutdown").ConfigureAwait(false);
            await WaitForExitAsync().ConfigureAwait(false);
        }

        public async Task<int> WaitForExitAsync()
        {
            int code = await _serverTask.WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
            await _serverToClient.Writer.CompleteAsync().ConfigureAwait(false);
            await _readerTask.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            return code;
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                await _clientToServer.Writer.CompleteAsync().ConfigureAwait(false);
                if (!_serverTask.IsCompleted)
                {
                    await _serverTask.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                }
            }
            catch
            {
            }

            try
            {
                await _serverToClient.Writer.CompleteAsync().ConfigureAwait(false);
                if (!_readerTask.IsCompleted)
                {
                    await _readerTask.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                }
            }
            catch
            {
            }

            _writer.Dispose();
            await _server.DisposeAsync().ConfigureAwait(false);
            _writeLock.Dispose();
        }

        private async Task WriteRawLineAsync(string line)
        {
            await _writeLock.WaitAsync().ConfigureAwait(false);
            try
            {
                await _writer.WriteLineAsync(line).ConfigureAwait(false);
            }
            finally
            {
                _writeLock.Release();
            }
        }

        private async Task ReadOutputLoopAsync()
        {
            using StreamReader reader = new(_serverToClient.Reader.AsStream(), Encoding.UTF8, leaveOpen: true);
            while (await reader.ReadLineAsync().ConfigureAwait(false) is string line)
            {
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                RawLines.Enqueue(line);
                using JsonDocument doc = JsonDocument.Parse(line);
                JsonElement root = doc.RootElement;
                string? type = root.TryGetProperty("type", out JsonElement typeEl) ? typeEl.GetString() : null;

                if (type == "event")
                {
                    JazTraceEvent? evt = root.Deserialize(StdioJsonContext.Default.JazTraceEvent);
                    if (evt is not null)
                    {
                        Events.Enqueue(evt);
                    }

                    continue;
                }

                if (type == "host_request")
                {
                    StdioHostRequest? req = root.Deserialize(StdioJsonContext.Default.StdioHostRequest);
                    if (req is not null && _hostRequestHandler is not null)
                    {
                        LmCompleteResult result = _hostRequestHandler(req);
                        StdioIncomingMessage replyMessage = new()
                        {
                            Type = "host_response",
                            Id = req.Id,
                            Result = JsonSerializer.SerializeToElement(result, StdioJsonContext.Default.LmCompleteResult)
                        };
                        string reply = JsonSerializer.Serialize(replyMessage, StdioJsonContext.Default.StdioIncomingMessage);
                        await WriteRawLineAsync(reply).ConfigureAwait(false);
                    }

                    continue;
                }

                if (root.TryGetProperty("id", out JsonElement idEl) &&
                    idEl.GetString() is string id &&
                    _responses.TryRemove(id, out TaskCompletionSource<JsonElement>? tcs))
                {
                    if (root.TryGetProperty("error", out JsonElement errorEl) && errorEl.ValueKind != JsonValueKind.Null)
                    {
                        tcs.TrySetException(new InvalidOperationException(errorEl.GetRawText()));
                    }
                    else if (root.TryGetProperty("result", out JsonElement resultEl))
                    {
                        tcs.TrySetResult(resultEl.Clone());
                    }
                    else
                    {
                        tcs.TrySetResult(default);
                    }
                }
            }
        }
    }
}
