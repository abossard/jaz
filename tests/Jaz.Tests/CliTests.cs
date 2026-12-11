using System.Text.Json.Nodes;
using Xunit;

namespace Jaz.Tests;

public sealed class CliOptionParserTests
{
    [Fact]
    public void Defaults_are_stable()
    {
        CliOptions options = OptionParser.Parse([]);

        Assert.Equal("copilot", options.Backend);
        Assert.Equal("auto", options.EffectiveModel);
        Assert.Equal("gpt-5-mini", OptionParser.Parse(["--backend", "foundry"]).EffectiveModel);
        Assert.Equal("mock", OptionParser.Parse(["--backend", "mock"]).EffectiveModel);
        Assert.Null(options.Model);
        Assert.Null(options.Endpoint);
        Assert.Null(options.ApiKey);
        Assert.Null(options.MaxCost);
        Assert.Null(options.MaxIterations);
        Assert.False(options.Plain);
        Assert.False(options.NoSave);
        Assert.Null(options.Command);
        Assert.Null(options.ScriptFile);
        Assert.False(options.Help);
    }

    [Fact]
    public void All_flags_are_parsed()
    {
        CliOptions options = OptionParser.Parse(
        [
            "--backend", "foundry",
            "--model", "model-id",
            "--endpoint", "https://example.test/project",
            "--api-key", "secret",
            "--max-cost", "1.25",
            "--max-iterations", "3",
            "--plain",
            "--no-save",
            "-c", "hello"
        ]);

        Assert.Equal("foundry", options.Backend);
        Assert.Equal("model-id", options.Model);
        Assert.Equal(new Uri("https://example.test/project"), options.Endpoint);
        Assert.Equal("secret", options.ApiKey);
        Assert.Equal(1.25m, options.MaxCost);
        Assert.Equal(3, options.MaxIterations);
        Assert.True(options.Plain);
        Assert.True(options.NoSave);
        Assert.Equal("hello", options.Command);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Command_or_script_file_is_parsed(bool command)
    {
        CliOptions options = OptionParser.Parse(
            command ? ["-c", "prompt"] : ["script.jaz"]);

        Assert.Equal(command ? "prompt" : null, options.Command);
        Assert.Equal(command ? null : "script.jaz", options.ScriptFile);
    }

    [Theory]
    [InlineData("--api-key", "secret")]
    [InlineData("--endpoint", "https://example.test")]
    public void Explicit_Copilot_rejects_Foundry_only_options(
        string option,
        string value)
    {
        CliUsageException error = Assert.Throws<CliUsageException>(
            () => OptionParser.Parse(
            [
                "--backend", "copilot",
                option, value
            ]));

        Assert.Contains("foundry backend", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("--max-cost", "-0.01")]
    [InlineData("--max-cost", "invalid")]
    [InlineData("--max-iterations", "0")]
    [InlineData("--max-iterations", "-1")]
    [InlineData("--max-iterations", "1.5")]
    [InlineData("--max-iterations", "invalid")]
    public void Invalid_limits_are_rejected(string option, string value)
    {
        Assert.Throws<CliUsageException>(
            () => OptionParser.Parse([option, value]));
    }

    [Theory]
    [InlineData("-h")]
    [InlineData("--help")]
    public void Help_flags_are_parsed(string option)
    {
        CliOptions options = OptionParser.Parse([option]);

        Assert.True(options.Help);
    }
}

public sealed class CliInputParserTests
{
    public static TheoryData<
        string,
        bool,
        string,
        string,
        string?,
        string?> Inputs => new()
    {
        { "!", false, "Toggle", string.Empty, null, null },
        { "!code", false, "Toggle", "code", null, null },
        { "x: int <- prompt", false, "TypedCapture", "prompt", "x", "int" },
        { "int x <- prompt", false, "TypedCapture", "prompt", "x", "int" },
        { "x <- prompt", false, "Capture", "prompt", "x", null },
        { "?value + 1", false, "Inspect", "value + 1", null, null },
        { "% prompt", false, "Agent", "prompt", null, null },
        { "/command args", false, "Command", "/command args", null, null },
        { "bare prompt", false, "Agent", "bare prompt", null, null },
        { "var value = 1;", true, "CSharp", "var value = 1;", null, null }
    };

    [Theory]
    [MemberData(nameof(Inputs))]
    public void Interactive_input_has_the_expected_shape(
        string input,
        bool csharpMode,
        string kind,
        string content,
        string? target,
        string? typeName)
    {
        ParsedInput parsed = InputParser.ParseInteractive(input, csharpMode);

        Assert.Equal(kind, parsed.Kind.ToString());
        Assert.Equal(content, parsed.Content);
        Assert.Equal(target, parsed.Target);
        Assert.Equal(typeName, parsed.TypeName);
    }
}

public sealed class CliSessionTests
{
    [Fact]
    public void Session_records_round_trip_as_json_lines()
    {
        using TestDirectory directory = TestDirectory.Create();
        string path = directory.File("round-trip.jsonl");
        using (SessionLog log = new(path))
        {
            log.WriteSession("interactive", currentDirectory: directory.Path);
            log.Prompt("hello", "answer", "int");
            log.CSharp("var value = 1;", "value");
        }

        IReadOnlyList<CliSessionRecord> records =
            new SessionReader(directory.Path).Read(path);

        Assert.Collection(
            records,
            record =>
            {
                Assert.Equal("session", record.Type);
                Assert.Equal(directory.Path, record.CurrentDirectory);
            },
            record =>
            {
                Assert.Equal("prompt", record.Type);
                Assert.Equal("hello", record.Prompt);
                Assert.Equal("answer", record.Target);
                Assert.Equal("int", record.ReturnType);
            },
            record =>
            {
                Assert.Equal("csharp", record.Type);
                Assert.Equal("var value = 1;", record.Code);
                Assert.Equal("value", record.Output);
            });
        Assert.All(
            File.ReadLines(path),
            line => JsonNode.Parse(line));
    }

    [Fact]
    public void Session_reader_ignores_a_truncated_tail()
    {
        using TestDirectory directory = TestDirectory.Create();
        string path = directory.File("truncated.jsonl");
        using (SessionLog log = new(path))
        {
            log.WriteSession("interactive", currentDirectory: directory.Path);
            log.Prompt("complete");
        }

        File.AppendAllText(path, """{"type":"prompt","prompt":"partial""");

        IReadOnlyList<CliSessionRecord> records =
            new SessionReader(directory.Path).Read(path);

        Assert.Equal(["session", "prompt"], records.Select(static record => record.Type));
    }

    [Fact]
    public async Task Session_logging_omits_backend_secrets()
    {
        using TestDirectory directory = TestDirectory.Create();
        const string secret = "secret-api-key";
        CliOptions options = new()
        {
            Backend = "foundry",
            ApiKey = secret
        };
        StringWriter output = new();
        ConsoleApp app = new(
            options,
            new StringReader($"answer{Environment.NewLine}/exit{Environment.NewLine}"),
            output,
            static _ => new MockLlm("return 1;"),
            output,
            interactive: true,
            directory.Path);

        Assert.Equal(0, await app.RunAsync());

        string json = File.ReadAllText(
            app.SessionLog.Path ??
            throw new InvalidOperationException("The session was not saved."));
        Assert.Contains("answer", json, StringComparison.Ordinal);
        Assert.DoesNotContain(secret, json, StringComparison.Ordinal);
    }

    [Fact]
    public void Session_reader_builds_nested_invocation_values()
    {
        using TestDirectory directory = TestDirectory.Create();
        string path = WriteInvocationSession(directory.Path);
        SessionReader reader = new(directory.Path);

        IReadOnlyDictionary<string, object?> values =
            reader.BuildValues(reader.Read(path));

        IReadOnlyDictionary<string, object?> root =
            Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(values["prev"]);
        Assert.Equal("root-value", root["answer"]);
        IReadOnlyList<object?> children =
            Assert.IsAssignableFrom<IReadOnlyList<object?>>(root["children"]);
        IReadOnlyDictionary<string, object?> child =
            Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(children[0]);
        Assert.Equal("child-value", child["answer"]);
    }

    internal static string WriteInvocationSession(string directory)
    {
        string path = Path.Combine(directory, "history.jsonl");
        using (SessionLog log = new(path))
        {
            log.WriteSession(
                "interactive",
                currentDirectory: Environment.CurrentDirectory);
            log.Write(new CliSessionRecord
            {
                Type = "invoke",
                InvokeId = "root",
                Prompt = "root prompt"
            });
            log.Write(new CliSessionRecord
            {
                Type = "invoke",
                InvokeId = "child",
                ParentInvokeId = "root",
                Prompt = "child prompt"
            });
            log.Write(new CliSessionRecord
            {
                Type = "invoke_end",
                InvokeId = "child",
                Outcome = "completed",
                Value = "child-value"
            });
            log.Write(new CliSessionRecord
            {
                Type = "invoke_end",
                InvokeId = "root",
                Outcome = "completed",
                Value = "root-value"
            });
        }

        return path;
    }
}

public sealed class CliConsoleAppTests
{
    [Fact]
    public async Task Interactive_mode_toggle_shares_values_with_agent_turns()
    {
        MockLlm llm = new("var agentValue = shared + 1; return agentValue;");
        string input = Lines(
            "!",
            "var shared = 41;",
            "!",
            "calculate",
            "?shared",
            "?agentValue",
            "/vars",
            "/steps",
            "/exit");

        (int exitCode, string output, _) = await RunInteractiveAsync(llm, input);

        Assert.Equal(0, exitCode);
        Assert.StartsWith("> cs> ", output, StringComparison.Ordinal);
        Assert.Contains("=> 42", output, StringComparison.Ordinal);
        Assert.Contains("shared (int): 41", output, StringComparison.Ordinal);
        Assert.Contains("agentValue (int): 42", output, StringComparison.Ordinal);
        Assert.Contains("step 1", output, StringComparison.Ordinal);
        Assert.Contains("var agentValue = shared + 1;", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Typed_captures_support_both_forms_and_are_inspectable()
    {
        MockLlm llm = new(
        [
            new LlmResponse("return 40;"),
            new LlmResponse("return 2;")
        ]);
        string input = Lines(
            "x: int <- first",
            "int y <- second",
            "?x + y",
            "/vars",
            "/exit");

        (int exitCode, string output, _) = await RunInteractiveAsync(llm, input);

        Assert.Equal(0, exitCode);
        Assert.Contains("x = 40", output, StringComparison.Ordinal);
        Assert.Contains("y = 2", output, StringComparison.Ordinal);
        Assert.Contains("x + y (int): 42", output, StringComparison.Ordinal);
        Assert.Contains("x (int): 40", output, StringComparison.Ordinal);
        Assert.Contains("y (int): 2", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Clear_resets_the_agent_conversation()
    {
        List<int> promptCounts = [];
        MockLlm llm = new(messages =>
        {
            promptCounts.Add(messages.Count(message =>
                message.Role == MessageRole.User &&
                (message.Content?.Contains(
                    "<prompt",
                    StringComparison.Ordinal) ?? false)));
            return new LlmResponse("return 1;");
        });
        string input = Lines(
            "first",
            "/clear",
            "second",
            "/exit");

        (int exitCode, string output, _) = await RunInteractiveAsync(llm, input);

        Assert.Equal(0, exitCode);
        Assert.Contains("Conversation cleared.", output, StringComparison.Ordinal);
        Assert.Equal([1, 1], promptCounts);
        Assert.Equal(2, llm.CallCount);
    }

    [Fact]
    public async Task Backend_command_reports_and_switches_backends()
    {
        List<string> backends = [];
        Func<CliOptions, ILlm> factory = options =>
        {
            backends.Add(options.Backend);
            return new MockLlm("return 1;");
        };
        StringWriter output = new();
        ConsoleApp app = CreateApp(
            Lines("/backend", "/backend foundry", "/backend mock", "/exit"),
            output,
            factory,
            interactive: true);

        int exitCode = await app.RunAsync();

        Assert.Equal(0, exitCode);
        Assert.Equal(["mock", "foundry", "mock"], backends);
        Assert.Contains("Backend: mock", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("Backend: foundry", output.ToString(), StringComparison.Ordinal);
        Assert.Equal("mock", app.Options.Backend);
    }

    [Fact]
    public async Task Command_option_executes_a_one_shot_CSharp_expression()
    {
        CliOptions options = OptionParser.Parse(["-c", "6 * 7"]) with
        {
            Backend = "mock",
            NoSave = true
        };
        StringWriter output = new();
        ConsoleApp app = new(
            options,
            new StringReader(string.Empty),
            output,
            static _ => new MockLlm("unused"),
            output,
            interactive: false);

        int exitCode = await app.RunAsync();

        Assert.Equal(0, exitCode);
        Assert.Equal($"42{Environment.NewLine}", output.ToString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Pipe_and_script_file_run_CSharp_lines(bool useFile)
    {
        using TestDirectory directory = TestDirectory.Create();
        const string script = "6 * 7;";
        string? scriptFile = null;
        if (useFile)
        {
            scriptFile = directory.File("script.jaz");
            File.WriteAllText(scriptFile, script + Environment.NewLine);
        }

        CliOptions options = new()
        {
            Backend = "mock",
            NoSave = true,
            ScriptFile = scriptFile
        };
        StringWriter output = new();
        ConsoleApp app = new(
            options,
            new StringReader(useFile ? string.Empty : script + Environment.NewLine),
            output,
            static _ => new MockLlm("unused"),
            output,
            interactive: false);

        int exitCode = await app.RunAsync();

        Assert.Equal(0, exitCode);
        Assert.Equal($"42{Environment.NewLine}", output.ToString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("1")]
    public async Task Interactive_output_respects_No_Color(string? noColor)
    {
        using EnvironmentVariableScope environment =
            new(("NO_COLOR", noColor));
        StringWriter output = new();
        ConsoleApp app = CreateApp(
            "/exit" + Environment.NewLine,
            output,
            static _ => new MockLlm("unused"),
            interactive: true,
            plain: false);

        Assert.Equal(0, await app.RunAsync());
        Assert.False(app.Style.Enabled);
        Assert.DoesNotContain(
            "\u001b[",
            output.ToString(),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sessions_command_lists_saved_sessions()
    {
        using TestDirectory directory = TestDirectory.Create();
        string path = directory.File("saved.jsonl");
        using (SessionLog log = new(path))
        {
            log.WriteSession(
                "interactive",
                currentDirectory: Environment.CurrentDirectory);
            log.Prompt("saved prompt");
        }

        StringWriter output = new();
        ConsoleApp app = CreateApp(
            Lines("/sessions", "/exit"),
            output,
            static _ => new MockLlm("unused"),
            interactive: true,
            sessionDirectory: directory.Path);

        Assert.Equal(0, await app.RunAsync());

        string text = output.ToString();
        Assert.Contains(
            Path.GetFileNameWithoutExtension(path),
            text,
            StringComparison.Ordinal);
        Assert.Contains("saved prompt", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Load_command_restores_the_saved_value_tree()
    {
        using TestDirectory directory = TestDirectory.Create();
        string path = CliSessionTests.WriteInvocationSession(directory.Path);
        StringWriter output = new();
        ConsoleApp app = CreateApp(
            Lines(
                "/load " + Path.GetFileNameWithoutExtension(path),
                "/vars",
                "/exit"),
            output,
            static _ => new MockLlm("unused"),
            interactive: true,
            sessionDirectory: directory.Path);

        Assert.Equal(0, await app.RunAsync());

        IReadOnlyDictionary<string, object?> values =
            app.Repl.GetNamespace(app.Repl.State);
        IReadOnlyDictionary<string, object?> root =
            Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(values["prev"]);
        Assert.Equal("root-value", root["answer"]);
        IReadOnlyList<object?> children =
            Assert.IsAssignableFrom<IReadOnlyList<object?>>(root["children"]);
        Assert.Equal(
            "child-value",
            Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(children[0])["answer"]);
        Assert.Contains("Loaded 1 saved value.", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("root-value", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("child-value", output.ToString(), StringComparison.Ordinal);
    }

    private static async Task<(int ExitCode, string Output, ConsoleApp App)>
        RunInteractiveAsync(
            MockLlm llm,
            string input)
    {
        StringWriter output = new();
        ConsoleApp app = CreateApp(
            input,
            output,
            _ => llm,
            interactive: true);
        int exitCode = await app.RunAsync();
        return (exitCode, output.ToString(), app);
    }

    private static ConsoleApp CreateApp(
        string input,
        TextWriter output,
        Func<CliOptions, ILlm> backendFactory,
        bool interactive,
        string? sessionDirectory = null,
        bool plain = true) =>
        new(
            new CliOptions
            {
                Backend = "mock",
                NoSave = sessionDirectory is null,
                Plain = plain
            },
            new StringReader(input),
            output,
            backendFactory,
            output,
            interactive,
            sessionDirectory);

    private static string Lines(params string[] values) =>
        string.Join(Environment.NewLine, values) + Environment.NewLine;
}
