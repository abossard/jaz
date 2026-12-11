using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Xunit;

namespace Jaz.Tests;

public sealed class EndToEndAgentTests
{
    [Fact]
    public async Task Agent_computes_updates_underscore_and_returns_in_a_later_turn()
    {
        MockLlm llm = new(
        [
            new LlmResponse("var value = 6 * 7; value;"),
            new LlmResponse("return _;")
        ]);
        CSharpRepl repl = NewRepl();
        Jaz.Configure(new JazConfig(llm, repl, new CodeOnlyProtocol()));
        JazThread thread = new();

        object? result = await Jaz.InvokeAsync(new InvokeRequest(thread: thread));

        Assert.Equal(42, result);
        Assert.Equal(2, llm.CallCount);
        Assert.Equal(42, thread.State is CSharpReplState state
            ? repl.GetNamespace(state)["_"]
            : throw new InvalidOperationException("Missing C# state."));
    }

    [Fact]
    public async Task Agent_recovers_from_syntax_and_sandbox_failures()
    {
        MockLlm llm = new(
        [
            new LlmResponse("class Broken { }"),
            new LlmResponse("""return File.ReadAllText("blocked.txt");"""),
            new LlmResponse("""return "recovered";""")
        ]);
        CSharpRepl repl = NewRepl();
        Jaz.Configure(new JazConfig(llm, repl, new CodeOnlyProtocol()));
        JazThread thread = new();

        object? result = await Jaz.InvokeAsync(new InvokeRequest(thread: thread));
        CSharpReplState state = Assert.IsType<CSharpReplState>(thread.State);

        Assert.Equal("recovered", result);
        Assert.Equal(3, llm.CallCount);
        Assert.IsType<CSharpSyntaxException>(state.History[0].Exception);
        Assert.IsType<FileAccessDeniedException>(state.History[1].Exception);
        Assert.Null(state.History[2].Exception);
    }

    [Fact]
    public async Task Agent_invokes_tool_and_nested_async_gather_tree()
    {
        JazTool doubleValue = new(
            "doubleValue",
            "Double a value.",
            [new JazParameter("value", "Value.")],
            static (call, _) => new ValueTask<object?>(
                Convert.ToInt32(call.Arguments["value"]) * 2));
        MockLlm llm = new(
        [
            new LlmResponse(
                """
                var direct = doubleValue(2);
                var children = await gather(ainvoke(value: 3), ainvoke(value: 4));
                return direct + children[0] + children[1];
                """),
            new LlmResponse("return value * 10;"),
            new LlmResponse("return value * 10;")
        ]);
        Jaz.Configure(new JazConfig(llm, NewRepl(), new CodeOnlyProtocol()));

        object? result = await Jaz.InvokeAsync(
            new InvokeRequest(new Dictionary<string, object?>
            {
                ["doubleValue"] = doubleValue
            }));

        Assert.Equal(74, result);
        Assert.Equal(3, llm.CallCount);
    }

    [Fact]
    public async Task Built_in_hooks_compose_across_code_return_and_iteration_stages()
    {
        MockLlm llm = new(
        [
            new LlmResponse("forbidden"),
            new LlmResponse("""return "wrong";"""),
            new LlmResponse("return 7;")
        ]);
        Jaz.Configure(new JazConfig(llm, NewRepl(), new CodeOnlyProtocol()));
        ReturnType<int> returnType = new(maxFailures: 2);
        ValidateReplCode validation = new(
            code => code == "forbidden" ? "vetoed" : null);
        BudgetForcing forcing = new(1, "continue once");
        IterationLimit iterations = new(3, warningHeadroom: 1, warningText: "final iteration");
        ObservingHook observer = new();

        int result = await Jaz.InvokeAsync(
            returnType,
            new InvokeRequest(),
            validation,
            forcing,
            iterations,
            observer);

        Assert.Equal(7, result);
        Assert.Equal(3, llm.CallCount);
        Assert.Contains(
            observer.Events.OfType<LlmQuerySend>().Last().Messages,
            message => message.Content == "final iteration");
    }

    [Fact]
    public async Task JazThread_continuation_reuses_live_variables_between_agent_turns()
    {
        MockLlm llm = new(
        [
            new LlmResponse("var total = 10; return total;"),
            new LlmResponse("total += 5; return total;")
        ]);
        Jaz.Configure(new JazConfig(llm, NewRepl(), new CodeOnlyProtocol()));
        JazThread thread = new();

        object? first = await Jaz.InvokeAsync(new InvokeRequest(thread: thread));
        object? second = await Jaz.InvokeAsync(new InvokeRequest(thread: thread));

        Assert.Equal(10, first);
        Assert.Equal(15, second);
        Assert.Equal(5, thread.Messages.Count);
        Assert.Equal(2, thread.Steps);
    }

    [Fact]
    public async Task Trajectory_record_and_replay_preserve_two_level_invoke_tree()
    {
        LlmResponse root = new("return await ainvoke(value: 5);", 1, 2, 0, 0.1m);
        LlmResponse child = new("return value * 2;", 3, 4, 1, 0.2m);
        Jaz.Configure(new JazConfig(
            new MockLlm([root, child]),
            NewRepl(),
            new CodeOnlyProtocol()));
        TrajectoryRecorder recorder = new();
        using (recorder.Activate())
        {
            Assert.Equal(10, await Jaz.InvokeAsync(new InvokeRequest()));
        }

        JsonElement trajectory = Assert.Single(recorder.GetTrajectories());
        JsonElement subtrajectory = Assert.Single(
            trajectory.GetProperty("subagent_trajectories").EnumerateArray());
        Assert.Equal(
            root.Content,
            FindAssistantCode(trajectory));
        Assert.Equal(
            child.Content,
            FindAssistantCode(subtrajectory));

        Jaz.Configure(new JazConfig(
            new MockLlm("must not execute"),
            NewRepl(),
            new CodeOnlyProtocol()));
        TrajectoryReplay replay = new(
        [
            [new LlmResponse(FindAssistantCode(trajectory))],
            [new LlmResponse(FindAssistantCode(subtrajectory))]
        ]);
        using (replay.Activate())
        {
            Assert.Equal(10, await Jaz.InvokeAsync(new InvokeRequest()));
        }

        Assert.Equal(0, replay.Remaining);
    }

    [Theory]
    [InlineData(2, 204)]
    [InlineData(3, 306)]
    public async Task Recursive_gather_tree_inherits_scope_and_enforces_depth_three(
        int multiplier,
        int expected)
    {
        int depthFourAttempts = 0;
        JazTool attemptDepthFour = new(
            "attemptDepthFour",
            "Attempt one invocation below the recursion limit.",
            async (_, token) =>
            {
                Interlocked.Increment(ref depthFourAttempts);
                return await Jaz.InvokeAsync(new InvokeRequest(), token);
            });
        MockLlm llm = new((messages, _) =>
        {
            string code = HasRenderedInput(messages, "kind", "branch")
                ?
                """
                var leaves = await gather(
                    ainvoke(kind: "leaf", branch: branch, ordinal: 0),
                    ainvoke(kind: "leaf", branch: branch, ordinal: 1));
                return (int)leaves[0] + (int)leaves[1];
                """
                : HasRenderedInput(messages, "kind", "leaf")
                    ?
                    """
                    var recursionStopped = false;
                    try {
                        await attemptDepthFour();
                    } catch (Exception error) {
                        recursionStopped = error.Message.Contains("maximum 3");
                    }
                    return recursionStopped
                        ? (branch * 10 + ordinal) * multiplier
                        : -1;
                    """
                    :
                    """
                    var branches = await gather(
                        ainvoke(kind: "branch", branch: 2),
                        ainvoke(kind: "branch", branch: 3));
                    return (int)branches[0] + (int)branches[1];
                    """;
            return new ValueTask<LlmResponse>(new LlmResponse(code));
        });
        Jaz.Configure(new JazConfig(llm, NewRepl(), new CodeOnlyProtocol()));
        RecursionLimit recursion = new(maximumDepth: 3);
        TrajectoryRecorder recorder = new();
        using IDisposable scope = JazScope.Enter(
            new Dictionary<string, object?>
            {
                ["multiplier"] = multiplier,
                ["attemptDepthFour"] = attemptDepthFour
            });
        using IDisposable recursionActivation = recursion.Activate();
        using IDisposable recorderActivation = recorder.Activate();

        int result = Convert.ToInt32(
            await Jaz.InvokeAsync(
                new InvokeRequest(new Dictionary<string, object?>
                {
                    ["kind"] = "root"
                })),
            CultureInfo.InvariantCulture);

        Assert.Equal(expected, result);
        Assert.Equal(7, llm.CallCount);
        Assert.Equal(4, depthFourAttempts);

        JsonElement root = Assert.Single(recorder.GetTrajectories());
        JsonElement[] all = FlattenTrajectories(root);
        Assert.Equal(11, all.Length);
        Assert.Equal(1, all.Count(static trajectory => Depth(trajectory) == 1));
        Assert.Equal(2, all.Count(static trajectory => Depth(trajectory) == 2));
        Assert.Equal(4, all.Count(static trajectory => Depth(trajectory) == 3));
        Assert.Equal(4, all.Count(static trajectory => Depth(trajectory) == 4));
        Assert.All(all, trajectory =>
            Assert.Equal(
                multiplier.ToString(CultureInfo.InvariantCulture),
                trajectory.GetProperty("extra")
                    .GetProperty("scope")
                    .GetProperty("multiplier")
                    .GetString()));
        Assert.All(
            all.Where(static trajectory => Depth(trajectory) == 3),
            static trajectory => Assert.True(
                trajectory.GetProperty("extra")
                    .GetProperty("recursion_disabled")
                    .GetBoolean()));
        Assert.All(
            all.Where(static trajectory => Depth(trajectory) != 3),
            static trajectory => Assert.False(
                trajectory.GetProperty("extra")
                    .GetProperty("recursion_disabled")
                    .GetBoolean()));
        Assert.All(
            all.Where(static trajectory => Depth(trajectory) == 4),
            static trajectory =>
            {
                JsonElement outcome = trajectory.GetProperty("extra")
                    .GetProperty("outcome");
                Assert.Equal("aborted", outcome.GetProperty("type").GetString());
                Assert.Contains(
                    "maximum 3",
                    outcome.GetProperty("exception").GetString(),
                    StringComparison.Ordinal);
            });

        JsonElement[] branches = Children(root);
        Assert.Equal(2, branches.Length);
        Assert.All(branches, branch =>
        {
            JsonElement[] leaves = Children(branch);
            Assert.Equal(2, leaves.Length);
            Assert.All(leaves, leaf => Assert.Single(Children(leaf)));
        });
    }

    [Theory]
    [InlineData(7)]
    [InlineData(9)]
    public async Task Combined_hooks_recover_across_parent_and_child_with_one_shared_budget(
        int finalValue)
    {
        int forbiddenExecutions = 0;
        JazTool forbiddenRuntimeCall = new(
            "runForbidden",
            "Run a test operation that code validation must reject.",
            (_, _) =>
            {
                Interlocked.Increment(ref forbiddenExecutions);
                return new ValueTask<object?>(42);
            });
        MockLlm llm = new((messages, _) =>
        {
            bool child = HasRenderedInput(messages, "stage", "child");
            int iteration = messages.Count(
                static message => message.Role == MessageRole.Assistant);
            LlmResponse response = (child, iteration) switch
            {
                (false, 0) => new LlmResponse(
                    "runForbidden(); return 99;",
                    costUsd: 0.01m),
                (false, 1) => new LlmResponse(
                    """return "wrong type";""",
                    costUsd: 0.02m),
                (true, 0) => new LlmResponse(
                    "return -1;",
                    costUsd: 0.03m),
                (true, 1) => new LlmResponse(
                    $"return {finalValue};",
                    costUsd: 0.04m),
                (false, 2) => new LlmResponse(
                    """return await ainvoke(stage: "child");""",
                    costUsd: 0.05m),
                _ => throw new InvalidOperationException(
                    $"Unexpected LLM request at {(child ? "child" : "root")} iteration {iteration}.")
            };
            return new ValueTask<LlmResponse>(response);
        });
        Jaz.Configure(new JazConfig(llm, NewRepl(), new CodeOnlyProtocol()));
        ReturnType<int> returnType = new(maxFailures: 2);
        ValidateReturn<int> validateReturn = new(
            value => value is >= 1 and <= 10
                ? null
                : "value must be between 1 and 10",
            maxFailures: 2);
        ValidateReplCode validateCode = new(
            code => code.Contains("runForbidden", StringComparison.Ordinal)
                ? "disallowed runtime call"
                : null,
            maxFailures: 2);
        BudgetForcing forcing = new(1, "reflect once");
        BudgetPool pool = new(maximumCostUsd: 0.20m, maximumCalls: 5);
        IterationLimit iterations = new(
            3,
            warningHeadroom: 1,
            warningText: "final iteration");
        ObservingHook observer = new();
        JazThread thread = new();
        using IDisposable returnTypeActivation = returnType.Activate();
        using IDisposable returnValidationActivation = validateReturn.Activate();
        using IDisposable codeValidationActivation = validateCode.Activate();
        using IDisposable forcingActivation = forcing.Activate();
        using IDisposable poolActivation = pool.Activate();
        using IDisposable iterationActivation = iterations.Activate();
        using IDisposable observerActivation = observer.Activate();

        int result = Convert.ToInt32(
            await Jaz.InvokeAsync(
                new InvokeRequest(
                    new Dictionary<string, object?>
                    {
                        ["runForbidden"] = forbiddenRuntimeCall
                    },
                    thread: thread)),
            CultureInfo.InvariantCulture);

        Assert.Equal(finalValue, result);
        Assert.Equal(0, forbiddenExecutions);
        Assert.Equal(5, llm.CallCount);
        Assert.Equal(5, pool.CompletedCalls);
        Assert.Equal(0.15m, pool.CostUsd);
        Assert.Equal(
        [
            "1:0",
            "1:1",
            "1:2",
            "2:0",
            "2:1"
        ],
            observer.Events
                .OfType<LlmQuerySend>()
                .Select(static @event => $"{@event.Depth}:{@event.Iteration}"));
        Assert.Equal(
        [
            "1:0:Continue",
            "1:1:Continue",
            "2:0:Continue",
            "2:1:Return",
            "1:2:Return"
        ],
            observer.Events
                .OfType<ReplExecExit>()
                .Select(ExecutionSignature));

        ReplExecExit[] exits = observer.Events.OfType<ReplExecExit>().ToArray();
        Assert.Contains(
            "disallowed runtime call",
            Continued(exits[0]).Output,
            StringComparison.Ordinal);
        Assert.True(ContainsException<BudgetForcingException>(Continued(exits[1]).Exception));
        Assert.True(ContainsException<BudgetForcingException>(Continued(exits[2]).Exception));

        LlmQuerySend finalRootSend = Assert.Single(
            observer.Events.OfType<LlmQuerySend>(),
            static @event => @event.Depth == 1 && @event.Iteration == 2);
        Assert.Contains(
            finalRootSend.Messages,
            static message => message.Content == "final iteration");

        CSharpReplState state = Assert.IsType<CSharpReplState>(thread.State);
        Assert.Equal(3, thread.Steps);
        Assert.Equal(3, state.History.Count);
        Assert.Contains(
            "disallowed runtime call",
            state.History[0].Exception?.Message,
            StringComparison.Ordinal);
        Assert.True(ContainsException<BudgetForcingException>(state.History[1].Exception));
        Assert.Null(state.History[2].Exception);
    }

    [Theory]
    [InlineData(4, "alpha", "alpha:8|verified")]
    [InlineData(9, "beta", "beta:18|verified")]
    public async Task Tools_and_sandboxed_files_recover_from_a_denied_sibling_read(
        int seed,
        string label,
        string expected)
    {
        string root = CreateWorkspaceTestDirectory();
        string workspace = Path.Combine(root, "workspace");
        string blockedDirectory = Path.Combine(root, "blocked");
        string reportPath = Path.Combine(workspace, "report.txt");
        string blockedPath = Path.Combine(blockedDirectory, "secret.txt");
        Directory.CreateDirectory(workspace);
        Directory.CreateDirectory(blockedDirectory);
        File.WriteAllText(blockedPath, "secret");

        try
        {
            int toolCalls = 0;
            int groupCalls = 0;
            JazTool enrich = new(
                "enrich",
                "Double a seed asynchronously.",
                [new JazParameter("seed", "Seed value.")],
                async (call, token) =>
                {
                    token.ThrowIfCancellationRequested();
                    await Task.Yield();
                    Interlocked.Increment(ref toolCalls);
                    return Convert.ToInt32(
                            call.Arguments["seed"],
                            CultureInfo.InvariantCulture)
                        * 2;
                });
            JazTool format = new(
                "format",
                "Format a report line.",
                [
                    new JazParameter("label", "Report label."),
                    new JazParameter("value", "Report value.")
                ],
                (call, _) =>
                {
                    Interlocked.Increment(ref groupCalls);
                    string text = Convert.ToString(
                        call.Arguments["label"],
                        CultureInfo.InvariantCulture)
                        + ":"
                        + Convert.ToString(
                            call.Arguments["value"],
                            CultureInfo.InvariantCulture);
                    return new ValueTask<object?>(text);
                });
            JazToolGroup reports = new("reports", [format]);
            string allowedPattern = Path.GetRelativePath(
                    Environment.CurrentDirectory,
                    workspace)
                .Replace('\\', '/') + "/**";
            CSharpRepl repl = new(new CSharpReplOptions
            {
                RejectFinishOnPrintedOutput = false,
                AllowedReadPaths = [allowedPattern],
                AllowedWritePaths = [allowedPattern]
            });
            MockLlm llm = new(
            [
                new LlmResponse(
                    """
                    var enriched = await enrich(seed);
                    var summary = reports.format(label, enriched);
                    File.WriteAllText(reportPath, summary);
                    var blocked = File.ReadAllText(blockedPath);
                    return blocked;
                    """),
                new LlmResponse(
                    """
                    var verified = File.ReadAllText(reportPath);
                    return verified == summary
                        ? verified + "|verified"
                        : "mismatch";
                    """)
            ]);
            Jaz.Configure(new JazConfig(llm, repl, new CodeOnlyProtocol()));
            JazThread thread = new();

            object? result = await Jaz.InvokeAsync(
                new InvokeRequest(
                    new Dictionary<string, object?>
                    {
                        ["enrich"] = enrich,
                        ["reports"] = reports,
                        ["seed"] = seed,
                        ["label"] = label,
                        ["reportPath"] = reportPath,
                        ["blockedPath"] = blockedPath
                    },
                    thread: thread));

            Assert.Equal(expected, result);
            Assert.Equal(expected[..^9], File.ReadAllText(reportPath));
            Assert.Equal(1, toolCalls);
            Assert.Equal(1, groupCalls);
            Assert.Equal(2, llm.CallCount);
            Assert.Equal(2, thread.Steps);
            CSharpReplState state = Assert.IsType<CSharpReplState>(thread.State);
            Assert.Equal(2, state.History.Count);
            Assert.IsType<FileAccessDeniedException>(state.History[0].Exception);
            Assert.Null(state.History[1].Exception);
        }
        finally
        {
            DeleteWorkspaceTestDirectory(root);
        }
    }

    [Theory]
    [InlineData(1, 23)]
    [InlineData(2, 66)]
    public async Task Atif_replays_a_recursive_gather_tree_and_detects_changed_inputs(
        int branchCount,
        int expected)
    {
        string directory = CreateWorkspaceTestDirectory();
        string trajectoryPath = Path.Combine(directory, "recursive-gather.atif.json");

        try
        {
            MockLlm sourceLlm = new((messages, _) =>
            {
                if (HasRenderedInput(messages, "kind", "branch"))
                {
                    return new ValueTask<LlmResponse>(new LlmResponse(
                        """
                        var leaves = await gather(
                            ainvoke(kind: "leaf", branch: branch, ordinal: 1),
                            ainvoke(kind: "leaf", branch: branch, ordinal: 2));
                        return (int)leaves[0] + (int)leaves[1];
                        """,
                        6,
                        3,
                        0,
                        0.02m));
                }

                if (HasRenderedInput(messages, "kind", "leaf"))
                {
                    return new ValueTask<LlmResponse>(new LlmResponse(
                        "return branch * 10 + ordinal;",
                        2,
                        1,
                        0,
                        0.005m));
                }

                return new ValueTask<LlmResponse>(new LlmResponse(
                    BuildRootReplayCode(branchCount),
                    10,
                    5,
                    2,
                    0.10m));
            });
            Jaz.Configure(new JazConfig(
                sourceLlm,
                NewRepl(),
                new CodeOnlyProtocol()));
            TrajectoryRecorder recorder = new(trajectoryPath);
            using (recorder.Activate())
            {
                Assert.Equal(
                    expected,
                    Convert.ToInt32(
                        await Jaz.InvokeAsync(
                            new InvokeRequest(
                                new Dictionary<string, object?>
                                {
                                    ["fanout"] = branchCount
                                })),
                        CultureInfo.InvariantCulture));
            }

            using JsonDocument document = JsonDocument.Parse(
                File.ReadAllBytes(trajectoryPath));
            JsonElement root = document.RootElement;
            Assert.Equal("ATIF-v1.7", root.GetProperty("schema_version").GetString());
            Assert.Equal(branchCount, Children(root).Length);
            Assert.All(
                Children(root),
                branch => Assert.Equal(2, Children(branch).Length));
            Assert.Equal(1 + branchCount * 3, FlattenTrajectories(root).Length);
            JsonElement finalMetrics = root.GetProperty("final_metrics");
            Assert.Equal(10, finalMetrics.GetProperty("total_prompt_tokens").GetInt32());
            Assert.Equal(5, finalMetrics.GetProperty("total_completion_tokens").GetInt32());
            Assert.Equal(2, finalMetrics.GetProperty("total_cached_tokens").GetInt32());
            Assert.Equal(0.10m, finalMetrics.GetProperty("total_cost_usd").GetDecimal());
            Assert.Equal(1, finalMetrics.GetProperty("total_steps").GetInt32());
            IReadOnlyList<LlmResponse[]> replayResponses = BuildReplayResponses(root);

            MockLlm replayLlm = FailingLlm();
            Jaz.Configure(new JazConfig(
                replayLlm,
                NewRepl(),
                new CodeOnlyProtocol()));
            TrajectoryReplay replay = new(replayResponses);
            using (replay.Activate())
            {
                Assert.Equal(
                    expected,
                    Convert.ToInt32(
                        await Jaz.InvokeAsync(
                            new InvokeRequest(
                                new Dictionary<string, object?>
                                {
                                    ["fanout"] = branchCount
                                })),
                        CultureInfo.InvariantCulture));
            }

            Assert.Equal(0, replayLlm.CallCount);
            Assert.Equal(0, replay.Remaining);

            MockLlm divergentLlm = FailingLlm();
            Jaz.Configure(llm: divergentLlm);
            TrajectoryReplay divergentReplay = new(replayResponses);
            using (divergentReplay.Activate())
            {
                InvalidOperationException error =
                    await Assert.ThrowsAsync<InvalidOperationException>(
                        () => Jaz.InvokeAsync(
                            new InvokeRequest(
                                new Dictionary<string, object?>
                                {
                                    ["fanout"] = branchCount + 1
                                })).AsTask());
                Assert.Contains("exhausted", error.Message, StringComparison.Ordinal);
            }

            Assert.Equal(0, divergentLlm.CallCount);
        }
        finally
        {
            DeleteWorkspaceTestDirectory(directory);
        }
    }

    [Theory]
    [InlineData(19, 42)]
    [InlineData(20, 44)]
    public async Task Foundry_retry_and_thread_continuation_switch_backend_mid_thread(
        int initialValue,
        int expected)
    {
        await using LocalFoundryServer primaryServer = new(
            new LocalFoundryReply(
                HttpStatusCode.TooManyRequests,
                """{"error":{"message":"temporary rate limit","code":"rate_limit"}}""",
                "0"),
            new LocalFoundryReply(
                HttpStatusCode.OK,
                FoundrySuccess(
                    $"var retained = {initialValue}; "
                    + "Console.WriteLine(\"seed=\" + retained);",
                    promptTokens: 11,
                    completionTokens: 7,
                    cachedTokens: 3,
                    reasoningTokens: 2)),
            new LocalFoundryReply(
                HttpStatusCode.OK,
                FoundrySuccess(
                    "retained += 2; return retained;",
                    promptTokens: 13,
                    completionTokens: 4,
                    cachedTokens: 5,
                    reasoningTokens: 1)));
        await using LocalFoundryServer secondaryServer = new(
            new LocalFoundryReply(
                HttpStatusCode.OK,
                FoundrySuccess(
                    "retained *= 2; "
                    + "Console.WriteLine(\"total=\" + retained);",
                    promptTokens: 17,
                    completionTokens: 5,
                    cachedTokens: 7,
                    reasoningTokens: 4)),
            new LocalFoundryReply(
                HttpStatusCode.OK,
                FoundrySuccess(
                    "return retained;",
                    promptTokens: 19,
                    completionTokens: 3,
                    cachedTokens: 2,
                    reasoningTokens: 2)));
        RetryPolicy immediateRetry = new(
            maxRetries: 1,
            minimumDelay: TimeSpan.Zero,
            maximumDelay: TimeSpan.Zero,
            retryAfterMaximum: TimeSpan.Zero,
            positiveJitterFraction: 0);
        using AzureFoundryLlm primary = new(new AzureFoundryOptions(
            primaryServer.Endpoint)
        {
            Model = "foundry-primary",
            ApiKey = "primary-key",
            ReasoningEffort = "medium",
            RetryPolicy = immediateRetry,
            Timeout = TimeSpan.FromSeconds(10)
        });
        using AzureFoundryLlm secondary = new(new AzureFoundryOptions(
            secondaryServer.Endpoint)
        {
            Model = "foundry-secondary",
            ApiKey = "secondary-key",
            ReasoningEffort = "high",
            RetryPolicy = new RetryPolicy(maxRetries: 0),
            Timeout = TimeSpan.FromSeconds(10)
        });
        Jaz.Configure(new JazConfig(primary, NewRepl(), new CodeOnlyProtocol()));
        ObservingHook observer = new();
        using IDisposable observerActivation = observer.Activate();
        JazThread thread = new();

        int first = Convert.ToInt32(
            await Jaz.InvokeAsync(new InvokeRequest(thread: thread)),
            CultureInfo.InvariantCulture);
        object? state = thread.State;
        int second = Convert.ToInt32(
            await Jaz.InvokeAsync(
                new InvokeRequest(
                    thread: thread,
                    configOverride: new ConfigOverride(llm: secondary))),
            CultureInfo.InvariantCulture);

        Assert.Equal(initialValue + 2, first);
        Assert.Equal(expected, second);
        Assert.Same(state, thread.State);
        CSharpReplState replState = Assert.IsType<CSharpReplState>(thread.State);
        Assert.Equal(expected, replState.Snapshot()["retained"]);
        Assert.Equal(4, thread.Steps);
        Assert.Equal(9, thread.Messages.Count);
        Assert.Contains($"seed={initialValue}", replState.History[0].Output, StringComparison.Ordinal);
        Assert.Contains($"total={expected}", replState.History[2].Output, StringComparison.Ordinal);

        InvokeEnter[] invokes = observer.Events.OfType<InvokeEnter>().ToArray();
        Assert.Equal(2, invokes.Length);
        Assert.Same(primary, invokes[0].Config.Llm);
        Assert.Same(secondary, invokes[1].Config.Llm);
        LlmQueryRetry retry = Assert.Single(
            observer.Events.OfType<LlmQueryRetry>());
        Assert.IsType<RateLimitException>(retry.Exception);
        Assert.Equal(TimeSpan.Zero, retry.Delay);
        Assert.Equal(2, retry.Attempt);

        LlmResponse[] responses = observer.Events
            .OfType<LlmQueryExit>()
            .Select(static @event => Assert.IsType<Completed<LlmResponse>>(
                @event.Outcome).Result)
            .ToArray();
        Assert.Equal([11L, 13L, 17L, 19L], responses.Select(
            static response => response.PromptTokens));
        Assert.Equal([7L, 4L, 5L, 3L], responses.Select(
            static response => response.CompletionTokens));
        Assert.Equal([3L, 5L, 7L, 2L], responses.Select(
            static response => response.CachedTokens));
        Assert.Equal(
            9L,
            responses.Sum(static response =>
                response.Extra["reasoning_tokens"].GetInt64()));

        Assert.Equal(3, primaryServer.RequestCount);
        Assert.Equal(2, secondaryServer.RequestCount);
        Assert.All(
            primaryServer.RequestBodies,
            static body =>
            {
                Assert.Contains(
                    "\"model\":\"foundry-primary\"",
                    body,
                    StringComparison.Ordinal);
                Assert.Contains(
                    "\"reasoning_effort\":\"medium\"",
                    body,
                    StringComparison.Ordinal);
            });
        Assert.All(
            secondaryServer.RequestBodies,
            static body =>
            {
                Assert.Contains(
                    "\"model\":\"foundry-secondary\"",
                    body,
                    StringComparison.Ordinal);
                Assert.Contains(
                    "\"reasoning_effort\":\"high\"",
                    body,
                    StringComparison.Ordinal);
            });
    }

    private static MockLlm FailingLlm() =>
        new(
            static (_, _) => ValueTask.FromException<LlmResponse>(
                new InvalidOperationException("A live LLM call was attempted.")),
            new ModelInfo("failing-live", CanReportCost: true));

    private static string BuildRootReplayCode(int branchCount)
    {
        string recordedGather = GatherBranches(branchCount);
        string divergentGather = GatherBranches(branchCount + 1);
        string recordedSum = SumBranches("recorded", branchCount);
        string divergentSum = SumBranches("divergent", branchCount + 1);
        return
            $$"""
              if (fanout == {{branchCount}}) {
                  var recorded = await {{recordedGather}};
                  return {{recordedSum}};
              }
              var divergent = await {{divergentGather}};
              return {{divergentSum}};
              """;
    }

    private static string GatherBranches(int count) =>
        "gather("
        + string.Join(
            ", ",
            Enumerable.Range(1, count)
                .Select(static branch =>
                    $"ainvoke(kind: \"branch\", branch: {branch})"))
        + ")";

    private static string SumBranches(string variable, int count) =>
        string.Join(
            " + ",
            Enumerable.Range(0, count)
                .Select(index => $"(int){variable}[{index}]"));

    private static IReadOnlyList<LlmResponse[]> BuildReplayResponses(
        JsonElement root)
    {
        List<LlmResponse[]> responses = [];
        AddReplayResponses(root, responses);
        return responses.AsReadOnly();
    }

    private static void AddReplayResponses(
        JsonElement trajectory,
        ICollection<LlmResponse[]> responses)
    {
        responses.Add(
            trajectory.GetProperty("steps")
                .EnumerateArray()
                .Where(static step =>
                    step.GetProperty("llm_call_count").GetInt32() == 1)
                .Select(static step =>
                {
                    JsonElement metrics = step.GetProperty("metrics");
                    return new LlmResponse(
                        step.GetProperty("message").GetString(),
                        metrics.GetProperty("prompt_tokens").GetInt64(),
                        metrics.GetProperty("completion_tokens").GetInt64(),
                        metrics.GetProperty("cached_tokens").GetInt64(),
                        metrics.GetProperty("cost_usd").GetDecimal());
                })
                .ToArray());
        foreach (JsonElement child in Children(trajectory))
        {
            AddReplayResponses(child, responses);
        }
    }

    private static string ExecutionSignature(ReplExecExit @event)
    {
        Completed<ExecResult> completed =
            Assert.IsType<Completed<ExecResult>>(@event.Outcome);
        return $"{@event.Depth}:{@event.Iteration}:{completed.Result.GetType().Name}";
    }

    private static Continue Continued(ReplExecExit @event)
    {
        Completed<ExecResult> completed =
            Assert.IsType<Completed<ExecResult>>(@event.Outcome);
        return Assert.IsType<Continue>(completed.Result);
    }

    private static bool ContainsException<T>(Exception? exception)
        where T : Exception
    {
        return exception switch
        {
            null => false,
            T => true,
            AggregateException aggregate => aggregate
                .Flatten()
                .InnerExceptions
                .Any(ContainsException<T>),
            _ => exception.InnerException is not null
                && ContainsException<T>(exception.InnerException)
        };
    }

    private static bool HasRenderedInput(
        IReadOnlyList<JazMessage> messages,
        string name,
        string expected)
    {
        string prompt = string.Join(
            Environment.NewLine,
            messages.Select(static message => message.Content ?? string.Empty));
        int start = prompt.IndexOf(
            $"<{name} type=",
            StringComparison.Ordinal);
        if (start < 0)
        {
            return false;
        }

        int valueStart = prompt.IndexOf('>', start);
        int valueEnd = prompt.IndexOf(
            $"</{name}>",
            valueStart < 0 ? start : valueStart,
            StringComparison.Ordinal);
        return valueStart >= 0
            && valueEnd >= 0
            && prompt[(valueStart + 1)..valueEnd].Trim()
                .Equals(expected, StringComparison.Ordinal);
    }

    private static JsonElement[] FlattenTrajectories(JsonElement trajectory)
    {
        List<JsonElement> result = [trajectory];
        foreach (JsonElement child in Children(trajectory))
        {
            result.AddRange(FlattenTrajectories(child));
        }

        return [.. result];
    }

    private static JsonElement[] Children(JsonElement trajectory) =>
        trajectory.GetProperty("subagent_trajectories")
            .EnumerateArray()
            .ToArray();

    private static int Depth(JsonElement trajectory) =>
        trajectory.GetProperty("extra").GetProperty("depth").GetInt32();

    private static string FoundrySuccess(
        string content,
        int promptTokens,
        int completionTokens,
        int cachedTokens,
        int reasoningTokens) =>
        "{\"choices\":[{\"finish_reason\":\"stop\",\"message\":{\"content\":"
        + JsonString(content)
        + "}}],\"usage\":{\"prompt_tokens\":"
        + promptTokens.ToString(CultureInfo.InvariantCulture)
        + ",\"completion_tokens\":"
        + completionTokens.ToString(CultureInfo.InvariantCulture)
        + ",\"prompt_tokens_details\":{\"cached_tokens\":"
        + cachedTokens.ToString(CultureInfo.InvariantCulture)
        + "},\"completion_tokens_details\":{\"reasoning_tokens\":"
        + reasoningTokens.ToString(CultureInfo.InvariantCulture)
        + "}}}";

    private static string JsonString(string value) =>
        "\"" + JsonEncodedText.Encode(value) + "\"";

    private static string CreateWorkspaceTestDirectory()
    {
        string path = Path.Combine(
            Environment.CurrentDirectory,
            ".jaz-end-to-end-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void DeleteWorkspaceTestDirectory(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
    }

    private static string? FindAssistantCode(JsonElement trajectory) =>
        trajectory.GetProperty("steps")
            .EnumerateArray()
            .Single(static step => step.GetProperty("llm_call_count").GetInt32() == 1)
            .GetProperty("message")
            .GetString();

    private static CSharpRepl NewRepl() =>
        new(new CSharpReplOptions
        {
            RejectFinishOnPrintedOutput = false
        });

    private sealed record LocalFoundryReply(
        HttpStatusCode StatusCode,
        string Body,
        string? RetryAfter = null);

    private sealed class LocalFoundryServer : IAsyncDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly Queue<LocalFoundryReply> _replies;
        private readonly List<string> _requestBodies = [];
        private readonly object _sync = new();
        private readonly CancellationTokenSource _cancellation = new();
        private readonly Task _serverTask;
        private int _disposed;

        public LocalFoundryServer(params LocalFoundryReply[] replies)
        {
            ArgumentNullException.ThrowIfNull(replies);
            _replies = new Queue<LocalFoundryReply>(replies);
            int port = ReservePort();
            string prefix = $"http://127.0.0.1:{port}/";
            Endpoint = new Uri(prefix + "models");
            _listener.Prefixes.Add(prefix);
            _listener.Start();
            _serverTask = ServeAsync();
        }

        public Uri Endpoint { get; }

        public int RequestCount
        {
            get
            {
                lock (_sync)
                {
                    return _requestBodies.Count;
                }
            }
        }

        public string[] RequestBodies
        {
            get
            {
                lock (_sync)
                {
                    return [.. _requestBodies];
                }
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            _cancellation.Cancel();
            _listener.Close();
            try
            {
                await _serverTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (ObjectDisposedException)
            {
            }

            _cancellation.Dispose();
        }

        private async Task ServeAsync()
        {
            try
            {
                while (!_cancellation.IsCancellationRequested)
                {
                    HttpListenerContext context = await _listener
                        .GetContextAsync()
                        .WaitAsync(_cancellation.Token)
                        .ConfigureAwait(false);
                    await RespondAsync(context).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
            catch (HttpListenerException)
            {
                if (!_cancellation.IsCancellationRequested)
                {
                    throw;
                }
            }
        }

        private async Task RespondAsync(HttpListenerContext context)
        {
            using StreamReader reader = new(
                context.Request.InputStream,
                context.Request.ContentEncoding ?? Encoding.UTF8,
                detectEncodingFromByteOrderMarks: true,
                bufferSize: 1024,
                leaveOpen: true);
            string body = await reader
                .ReadToEndAsync(_cancellation.Token)
                .ConfigureAwait(false);
            LocalFoundryReply reply;
            lock (_sync)
            {
                _requestBodies.Add(body);
                reply = _replies.TryDequeue(out LocalFoundryReply? configured)
                    ? configured
                    : new LocalFoundryReply(
                        HttpStatusCode.InternalServerError,
                        """{"error":{"message":"No queued response","code":"server"}}""");
            }

            byte[] bytes = Encoding.UTF8.GetBytes(reply.Body);
            context.Response.StatusCode = (int)reply.StatusCode;
            context.Response.ContentType = "application/json; charset=utf-8";
            context.Response.ContentLength64 = bytes.LongLength;
            if (reply.RetryAfter is not null)
            {
                context.Response.Headers["Retry-After"] = reply.RetryAfter;
            }

            try
            {
                await context.Response.OutputStream
                    .WriteAsync(bytes, _cancellation.Token)
                    .ConfigureAwait(false);
            }
            finally
            {
                context.Response.Close();
            }
        }

        private static int ReservePort()
        {
            TcpListener listener = new(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                return ((IPEndPoint)listener.LocalEndpoint).Port;
            }
            finally
            {
                listener.Stop();
            }
        }
    }
}
