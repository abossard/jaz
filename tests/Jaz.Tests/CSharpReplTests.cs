using System.Text.Json.Nodes;
using Xunit;

namespace Jaz.Tests;

public sealed class CSharpReplTests
{
    public static TheoryData<string, string> AcceptedPrograms => new()
    {
        { "int left = 8; var right = 3; return left * right + 2 - 1;", "25" },
        { "return 7 % 4 == 3 && 9 / 2 == 4;", "true" },
        { """var name = "jaz"; return $"hello {name}!";""", "hello jaz!" },
        { """return @"a""b";""", "a\"b" },
        { "return \"\"\"raw code\"\"\";", "raw code" },
        { "var n = -1; if (n < 0) { n = 4; } else { n = 9; } return n;", "4" },
        { "var sum = 0; for (var i = 1; i <= 4; i++) { sum += i; } return sum;", "10" },
        { "var sum = 0; foreach (var value in [2, 3, 5]) { sum += value; } return sum;", "10" },
        { "var n = 0; while (n < 3) { n++; } return n;", "3" },
        { "var n = 0; do { n++; } while (n < 2); return n;", "2" },
        { "var n = 2; switch (n) { case 1: return \"one\"; case 2: return \"two\"; default: return \"other\"; }", "two" },
        { "var n = 0; try { throw new Exception(\"expected\"); } catch (Exception error) { n = error.Message.Length; } finally { n += 2; } return n;", "10" },
        { "int twice(int value) => value * 2; return twice(6);", "12" },
        { "var scale = (int value) => value * 3; return scale(5);", "15" },
        { "return [1, 2, 3, 4].Where(x => x % 2 == 0).Select(x => x * 10).Sum();", "60" },
        { "return Math.Max(Math.Abs(-7), Math.Pow(2, 3));", "8" },
        { """var text = "  jaz  "; var parts = new List<string>(); parts.Add("a"); parts.Add("b"); return text.Trim().ToUpperInvariant() + ":" + string.Join("-", parts);""", "JAZ:a-b" },
        { "var list = new List<int>(); list.Add(2); list.AddRange([3, 4]); return list.Count + list[1];", "6" },
        { """var map = new Dictionary<string, int>(); map.Add("answer", 42); return map["answer"];""", "42" },
        { """var node = JsonNode.Parse("{\"x\":9}"); return node["x"].GetValue<int>();""", "9" },
        { """return Regex.IsMatch("abc123", @"\d+");""", "true" },
        { "return new DateTime(2024, 1, 2).AddDays(3).Day;", "5" }
    };

    public static TheoryData<string> MarkupProgramVariants => new()
    {
        "```csharp\nreturn 42;\n```",
        "```\nreturn 42;\n```",
        "Here's the code:\n```cs\nreturn 42;\n```",
        "<parameter name=\"code\">\nreturn 42;\n</parameter>",
        "Here is the code:\nreturn 42;\nThis is the result."
    };

    public static TheoryData<string, string> ValidMarkupValues => new()
    {
        {
            """return "```csharp\nreturn 1;\n```";""",
            "```csharp\nreturn 1;\n```"
        },
        {
            """return "<parameter name=\"code\">return 2;</parameter>";""",
            """<parameter name="code">return 2;</parameter>"""
        }
    };

    public static TheoryData<string, string> InterpolatedPrograms => new()
    {
        {
            """var items = new List<string> { "a", "b" }; return $"Slow: {string.Join(", ", items)}";""",
            "Slow: a, b"
        },
        {
            """return $"{new[]{1, 2, 3}.Length}";""",
            "3"
        }
    };

    public static TheoryData<string, string> RuntimeTextPrograms => new()
    {
        { "var values = new List<int> { 1, 2 }; Console.WriteLine(values);", "[1, 2]\n" },
        { "var values = new List<int> { 1, 2 }; print(values);", "[1, 2]\n" },
        { """var values = new List<int> { 1, 2 }; return $"values={values}";""", "values=[1, 2]" },
        { "var values = new List<int> { 1, 2 }; return \"values=\" + values;", "values=[1, 2]" }
    };

    public static TheoryData<string, string> RuntimeErgonomicsPrograms => new()
    {
        {
            """var builder = new StringBuilder(); builder.Append("a"); builder.AppendLine(); builder.Append(2); var text = builder.ToString().Replace("\r", "").Replace("\n", "|"); builder.Clear(); return text + "|" + builder.Length;""",
            "a|2|0"
        },
        {
            """return Convert.ToInt32(1.9) + "|" + Convert.ToInt64("2") + "|" + Convert.ToDouble("2.5") + "|" + Convert.ToDecimal("3.5") + "|" + Convert.ToBoolean("true") + "|" + Convert.ToString(new List<int> { 1, 2 });""",
            "2|2|2.5|3.5|True|[1, 2]"
        },
        {
            "return int.MaxValue + \"|\" + int.MinValue + \"|\" + long.MaxValue + \"|\" + long.MinValue;",
            "2147483647|-2147483648|9223372036854775807|-9223372036854775808"
        },
        {
            """return char.IsDigit('7') + "|" + char.IsLetter('A') + "|" + char.IsLetterOrDigit('!') + "|" + char.IsWhiteSpace(' ') + "|" + char.ToUpper('a') + "|" + char.ToLowerInvariant('Z');""",
            "True|True|False|True|A|z"
        },
        {
            """var groups = new List<int> { 1, 2, 3, 4 }.GroupBy(value => value % 2).ToList(); return groups[0].Key + ":" + groups[0].Count;""",
            "1:2"
        },
        {
            "return new List<int> { 12, 2, 11, 1 }.OrderBy(value => value / 10).ThenByDescending(value => value).ToList();",
            "[2, 1, 12, 11]"
        }
    };

    [Theory]
    [MemberData(nameof(AcceptedPrograms))]
    public async Task CSharpRepl_accepts_and_evaluates_supported_subset(
        string source,
        string expected)
    {
        (CSharpRepl repl, CSharpReplState state) = Repl();

        ExecResult result = await repl.ExecuteAsync(state, source, "accepted");

        if (result is Continue failed)
        {
            Assert.Fail(failed.Output);
        }

        Return returned = Assert.IsType<Return>(result);
        Assert.Equal(expected, ValueRenderer.RenderText(returned.Value));
    }

    [Theory]
    [MemberData(nameof(MarkupProgramVariants))]
    public async Task CSharpRepl_tolerates_markup_and_prose_only_after_raw_parse_fails(
        string source)
    {
        (CSharpRepl repl, CSharpReplState state) = Repl(
            new CSharpReplOptions
            {
                RejectFinishOnPrintedOutput = false,
                TolerateMarkupAndProse = true
            });

        Return result = Assert.IsType<Return>(
            await repl.ExecuteAsync(state, source, "tolerant"));

        Assert.Equal(42, result.Value);
    }

    [Fact]
    public async Task CSharpRepl_does_not_tolerate_markup_when_option_is_disabled()
    {
        (CSharpRepl repl, CSharpReplState state) = Repl();

        Continue result = Assert.IsType<Continue>(
            await repl.ExecuteAsync(state, "```csharp\nreturn 42;\n```", "strict"));

        Assert.IsType<CSharpSyntaxException>(result.Exception);
    }

    [Theory]
    [MemberData(nameof(ValidMarkupValues))]
    public async Task CSharpRepl_parses_valid_markup_text_verbatim(
        string source,
        string expected)
    {
        (CSharpRepl repl, CSharpReplState state) = Repl(
            new CSharpReplOptions
            {
                RejectFinishOnPrintedOutput = false,
                TolerateMarkupAndProse = true
            });

        Return result = Assert.IsType<Return>(
            await repl.ExecuteAsync(state, source, "valid-markup"));

        Assert.Equal(expected, result.Value);
    }

    [Theory]
    [MemberData(nameof(InterpolatedPrograms))]
    public async Task CSharpRepl_lexes_quotes_and_nested_braces_in_interpolation(
        string source,
        string expected)
    {
        (CSharpRepl repl, CSharpReplState state) = Repl();

        Return result = Assert.IsType<Return>(
            await repl.ExecuteAsync(state, source, "interpolation"));

        Assert.Equal(expected, result.Value);
    }

    [Theory]
    [MemberData(nameof(RuntimeTextPrograms))]
    public async Task CSharpRepl_renders_collections_as_readable_text(
        string source,
        string expected)
    {
        (CSharpRepl repl, CSharpReplState state) = Repl();

        ExecResult result = await repl.ExecuteAsync(state, source, "runtime-text");
        string actual = result switch
        {
            Return returned => ValueRenderer.RenderText(returned.Value),
            Continue continued => continued.Output.Replace("\r\n", "\n", StringComparison.Ordinal),
            _ => throw new InvalidOperationException("Unexpected result.")
        };

        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData("1 + 1;", "2\n")]
    [InlineData("var values = [1, 2]; values;", "[1, 2]\n")]
    [InlineData("Console.WriteLine(\"seen\"); 2;", "seen\n")]
    public async Task CSharpRepl_echoes_only_a_silent_final_expression(
        string source,
        string expected)
    {
        (CSharpRepl repl, CSharpReplState state) = Repl(
            new CSharpReplOptions
            {
                EchoLastExpression = true,
                RejectFinishOnPrintedOutput = false
            });

        Continue result = Assert.IsType<Continue>(
            await repl.ExecuteAsync(state, source, "echo"));

        Assert.Null(result.Exception);
        Assert.Equal(
            expected.Replace("\n", Environment.NewLine, StringComparison.Ordinal),
            result.Output);
    }

    [Theory]
    [InlineData("return \"done\"", "done")]
    [InlineData("return \"\"\"several\nlines\"\"\"", "several\nlines")]
    public async Task CSharpRepl_accepts_an_omitted_final_semicolon(
        string source,
        string expected)
    {
        (CSharpRepl repl, CSharpReplState state) = Repl();

        Return result = Assert.IsType<Return>(
            await repl.ExecuteAsync(state, source, "optional-semicolon"));

        Assert.Equal(expected, result.Value);
    }

    [Theory]
    [MemberData(nameof(RuntimeErgonomicsPrograms))]
    public async Task CSharpRepl_supports_common_runtime_ergonomics(
        string source,
        string expected)
    {
        (CSharpRepl repl, CSharpReplState state) = Repl();

        Return result = Assert.IsType<Return>(
            await repl.ExecuteAsync(state, source, "runtime-ergonomics"));

        Assert.Equal(expected, ValueRenderer.RenderText(result.Value));
    }

    [Theory]
    [InlineData("var values = new List<int>(); return values.Missing;")]
    [InlineData("var values = new List<int>(); return values.Missing();")]
    public async Task CSharpRepl_reports_receiver_and_name_for_unsupported_member(
        string source)
    {
        (CSharpRepl repl, CSharpReplState state) = Repl();

        Continue result = Assert.IsType<Continue>(
            await repl.ExecuteAsync(
                state,
                source,
                "unsupported-member"));

        Assert.Equal(
            "The member 'List.Missing' is not supported.",
            Assert.IsType<InvalidOperationException>(result.Exception).Message);
    }

    [Fact]
    public async Task SharedCSharpRepl_enables_live_model_ergonomics()
    {
        SharedCSharpRepl repl = new();

        Return fenced = Assert.IsType<Return>(
            await repl.ExecuteAsync(repl.State, "```csharp\nreturn 42;\n```", "shared-fence"));
        Continue echoed = Assert.IsType<Continue>(
            await repl.ExecuteAsync(repl.State, "6 * 7;", "shared-echo"));

        Assert.Equal(42, fenced.Value);
        Assert.Equal($"42{Environment.NewLine}", echoed.Output);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public async Task Root_variable_redeclaration_allows_exact_cell_reruns(
        int submissionCount)
    {
        (CSharpRepl repl, CSharpReplState state) = Repl();
        const string source =
            "var sorted = [3, 1, 2]; sorted.Sort();";
        object? previous = null;

        for (int index = 0; index < submissionCount; index++)
        {
            Continue continued = Assert.IsType<Continue>(
                await repl.ExecuteAsync(state, source, $"rerun-{index}"));
            Assert.Null(continued.Exception);

            List<object?> sorted = Assert.IsType<List<object?>>(
                repl.GetNamespace(state)["sorted"]);
            Assert.Equal([1, 2, 3], sorted.Cast<int>().ToArray());
            if (previous is not null)
            {
                Assert.NotSame(previous, sorted);
            }

            previous = sorted;
        }
    }

    [Theory]
    [InlineData("var x = 1;", """var x = "hello"; return x;""", "hello")]
    [InlineData("int x = 1;", """string x = "hi"; return x;""", "hi")]
    public async Task Root_variable_redeclaration_allows_type_changes(
        string first,
        string second,
        string expected)
    {
        (CSharpRepl repl, CSharpReplState state) = Repl();

        Continue initial = Assert.IsType<Continue>(
            await repl.ExecuteAsync(state, first, "type-first"));
        Assert.Null(initial.Exception);
        Return returned = Assert.IsType<Return>(
            await repl.ExecuteAsync(state, second, "type-second"));

        Assert.Equal(expected, returned.Value);
    }

    [Theory]
    [InlineData(
        "int Transform(int value) => value * 2;",
        "int Transform(int value) => value + 3; return Transform(5);",
        8)]
    [InlineData(
        "int Transform(int value) => value - 1;",
        "int Transform(int value) => value * 4; return Transform(5);",
        20)]
    public async Task Root_local_function_redeclaration_replaces_prior_binding(
        string first,
        string second,
        int expected)
    {
        (CSharpRepl repl, CSharpReplState state) = Repl();

        Continue initial = Assert.IsType<Continue>(
            await repl.ExecuteAsync(state, first, "function-first"));
        Assert.Null(initial.Exception);
        Return returned = Assert.IsType<Return>(
            await repl.ExecuteAsync(state, second, "function-second"));

        Assert.Equal(expected, returned.Value);
    }

    [Theory]
    [InlineData("var x = 1; var x = 2;", "x")]
    [InlineData("""int x = 1; string x = "two";""", "x")]
    [InlineData(
        "int F(int value) => value; int F(int value) => value + 1;",
        "F")]
    public async Task Duplicate_root_declaration_in_same_submission_still_fails(
        string source,
        string name)
    {
        (CSharpRepl repl, CSharpReplState state) = Repl();

        Continue continued = Assert.IsType<Continue>(
            await repl.ExecuteAsync(state, source, "root-duplicate"));
        InvalidOperationException error =
            Assert.IsType<InvalidOperationException>(continued.Exception);

        Assert.Equal($"The name '{name}' is already declared in this scope.", error.Message);
    }

    [Theory]
    [InlineData("{ var x = 1; var x = 2; }", "x")]
    [InlineData(
        "{ int F(int value) => value; int F(int value) => value + 1; }",
        "F")]
    public async Task Duplicate_nested_declaration_in_same_scope_still_fails(
        string source,
        string name)
    {
        (CSharpRepl repl, CSharpReplState state) = Repl();

        Continue continued = Assert.IsType<Continue>(
            await repl.ExecuteAsync(state, source, "nested-duplicate"));
        InvalidOperationException error =
            Assert.IsType<InvalidOperationException>(continued.Exception);

        Assert.Equal($"The name '{name}' is already declared in this scope.", error.Message);
    }

    [Theory]
    [InlineData("var inp = 2;")]
    [InlineData("int inp = 2;")]
    public async Task Root_redeclaration_of_protected_input_still_fails(
        string source)
    {
        (CSharpRepl repl, CSharpReplState state) = Repl(
            inputs: new Dictionary<string, object?> { ["inp"] = 1 });

        Continue continued = Assert.IsType<Continue>(
            await repl.ExecuteAsync(state, source, "protected-redeclaration"));

        Assert.IsType<ReplInputConflictException>(continued.Exception);
        Assert.Equal(1, repl.GetNamespace(state)["inp"]);
    }

    [Theory]
    [InlineData("-")]
    [InlineData("+")]
    [InlineData("!")]
    [InlineData("(")]
    [InlineData(")")]
    [InlineData(",")]
    [InlineData(";")]
    [InlineData("=>")]
    [InlineData("{")]
    [InlineData("}")]
    [InlineData("[")]
    [InlineData("]")]
    [InlineData("=")]
    public async Task String_literal_syntax_characters_remain_values(string value)
    {
        (CSharpRepl repl, CSharpReplState state) = Repl();
        string literal = $"\"{value}\"";

        ExecResult result = await repl.ExecuteAsync(
            state,
            $"{{ {literal}; }} return _;",
            "literal-syntax");

        Return returned = Assert.IsType<Return>(result);
        Assert.Equal(value, returned.Value);
    }

    [Theory]
    [InlineData("class Sample { }")]
    [InlineData("using System;")]
    [InlineData("unsafe { }")]
    [InlineData("public int answer = 42;")]
    [InlineData("dynamic answer = 42;")]
    [InlineData("return new FileStream(\"x\", FileMode.Open);")]
    public async Task Disallowed_syntax_is_a_recoverable_CSharpSyntaxException(
        string source)
    {
        (CSharpRepl repl, CSharpReplState state) = Repl();

        ExecResult result = await repl.ExecuteAsync(state, source, "syntax");

        Continue continued = Assert.IsType<Continue>(result);
        CSharpSyntaxException error = Assert.IsType<CSharpSyntaxException>(
            continued.Exception);
        Assert.True(error.Line >= 1);
        Assert.True(error.Column >= 1);
    }

    [Fact]
    public async Task Return_sets_last_expression_and_delivers_value()
    {
        (CSharpRepl repl, CSharpReplState state) = Repl();

        Return result = Assert.IsType<Return>(
            await repl.ExecuteAsync(state, "return 6 * 7;", "return"));

        Assert.Equal(42, result.Value);
        Assert.Equal(42, repl.GetNamespace(state)["_"]);
    }

    [Fact]
    public async Task Bare_expression_updates_last_expression_without_finishing()
    {
        (CSharpRepl repl, CSharpReplState state) = Repl();

        Continue result = Assert.IsType<Continue>(
            await repl.ExecuteAsync(state, "6 * 7;", "expression"));

        Assert.Null(result.Exception);
        Assert.Equal(42, repl.GetNamespace(state)["_"]);
    }

    [Fact]
    public async Task Ordinary_throw_is_a_terminal_Raise_by_default()
    {
        (CSharpRepl repl, CSharpReplState state) = Repl();

        Raise result = Assert.IsType<Raise>(
            await repl.ExecuteAsync(
                state,
                """throw new InvalidOperationException("expected");""",
                "throw"));

        Assert.Equal("expected", result.Exception.Message);
    }

    [Fact]
    public async Task Caught_throw_remains_inside_the_script()
    {
        (CSharpRepl repl, CSharpReplState state) = Repl();

        Return result = Assert.IsType<Return>(
            await repl.ExecuteAsync(
                state,
                """
                try {
                    throw new Exception("caught");
                } catch (Exception error) {
                    return error.Message;
                }
                """,
                "caught"));

        Assert.Equal("caught", result.Value);
    }

    [Fact]
    public async Task FatalException_from_tool_crosses_the_REPL_boundary()
    {
        JazTool fatal = new(
            "fatal",
            "Fail.",
            static (_, _) => ValueTask.FromException<object?>(
                new FatalException("fatal tool")));
        (CSharpRepl repl, CSharpReplState state) = Repl(
            inputs: new Dictionary<string, object?> { ["fatal"] = fatal });

        FatalException error = await Assert.ThrowsAsync<FatalException>(
            () => repl.ExecuteAsync(state, "fatal();", "fatal").AsTask());

        Assert.Equal("fatal tool", error.Message);
    }

    [Fact]
    public async Task Protected_input_assignment_is_recoverable_until_binding_is_dropped()
    {
        (CSharpRepl repl, CSharpReplState state) = Repl(
            inputs: new Dictionary<string, object?> { ["answer"] = 1 });

        Continue rejected = Assert.IsType<Continue>(
            await repl.ExecuteAsync(state, "answer = 2;", "protected"));
        Assert.IsType<ReplInputConflictException>(rejected.Exception);
        Assert.Equal(1, repl.GetNamespace(state)["answer"]);

        repl.DropFromNamespace(state, ["answer"]);
        Return accepted = Assert.IsType<Return>(
            await repl.ExecuteAsync(
                state,
                "var answer = 2; return answer;",
                "released"));
        Assert.Equal(2, accepted.Value);
    }

    [Fact]
    public async Task RejectFinishOnPrintedOutput_turns_return_into_recoverable_error()
    {
        (CSharpRepl repl, CSharpReplState state) = Repl(
            new CSharpReplOptions { RejectFinishOnPrintedOutput = true });

        Continue result = Assert.IsType<Continue>(
            await repl.ExecuteAsync(
                state,
                "Console.WriteLine(\"seen\"); return 42;",
                "printed"));

        Assert.IsType<InvalidEffectException>(result.Exception);
        Assert.Contains("seen", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AllowRaise_false_turns_raise_into_recoverable_error()
    {
        (CSharpRepl repl, CSharpReplState state) = Repl(
            new CSharpReplOptions { AllowRaise = false });

        Continue result = Assert.IsType<Continue>(
            await repl.ExecuteAsync(
                state,
                """throw new Exception("recover");""",
                "recover"));

        Exception error = Assert.IsAssignableFrom<Exception>(result.Exception);
        Assert.Equal("recover", error.Message);
    }

    [Fact]
    public async Task AsyncLocal_console_capture_keeps_parallel_execution_output_separate()
    {
        TaskCompletionSource bothStarted = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        int started = 0;
        JazTool leftWait = CreateGateTool("leftWait", bothStarted, () => Interlocked.Increment(ref started));
        JazTool rightWait = CreateGateTool("rightWait", bothStarted, () => Interlocked.Increment(ref started));
        CSharpRepl repl = new();
        CSharpReplState left = repl.Initialize(TestValues.Initialization(
            new Dictionary<string, object?> { ["wait"] = leftWait }));
        CSharpReplState right = repl.Initialize(TestValues.Initialization(
            new Dictionary<string, object?> { ["wait"] = rightWait }));

        Task<ExecResult> leftTask = repl.ExecuteAsync(
            left,
            """Console.WriteLine("L1"); wait(); Console.WriteLine("L2");""",
            "left").AsTask();
        Task<ExecResult> rightTask = repl.ExecuteAsync(
            right,
            """Console.WriteLine("R1"); wait(); Console.WriteLine("R2");""",
            "right").AsTask();
        Continue[] results = (await Task.WhenAll(leftTask, rightTask))
            .Select(static result => Assert.IsType<Continue>(result))
            .ToArray();

        Assert.Equal(2, started);
        Assert.Contains("L1", results[0].Output, StringComparison.Ordinal);
        Assert.Contains("L2", results[0].Output, StringComparison.Ordinal);
        Assert.DoesNotContain("R", results[0].Output, StringComparison.Ordinal);
        Assert.Contains("R1", results[1].Output, StringComparison.Ordinal);
        Assert.Contains("R2", results[1].Output, StringComparison.Ordinal);
        Assert.DoesNotContain("L", results[1].Output, StringComparison.Ordinal);

        static JazTool CreateGateTool(
            string name,
            TaskCompletionSource bothStarted,
            Func<int> start)
        {
            return new JazTool(
                name,
                "Wait for both REPLs.",
                async (_, token) =>
                {
                    if (start() == 2)
                    {
                        bothStarted.TrySetResult();
                    }

                    await bothStarted.Task.WaitAsync(token);
                    return null;
                });
        }
    }

    [Fact]
    public async Task JazTool_validates_and_converts_named_and_positional_arguments()
    {
        JazTool tool = new(
            "parse",
            "Parse an integer.",
            [
                new JazParameter(
                    "value",
                    "Text value.",
                    parser: static (input, out value, out error) =>
                    {
                        bool parsed = int.TryParse(input?.ToString(), out int number);
                        value = parsed ? number : null;
                        error = parsed ? null : "invalid integer";
                        return parsed;
                    })
            ],
            static (call, _) => new ValueTask<object?>(
                (int)call.Arguments["value"]! * 2));
        (CSharpRepl repl, CSharpReplState state) = Repl(
            inputs: new Dictionary<string, object?> { ["parse"] = tool });

        Return positional = Assert.IsType<Return>(
            await repl.ExecuteAsync(state, """return parse("21");""", "tool-position"));
        Return named = Assert.IsType<Return>(
            await repl.ExecuteAsync(
                state,
                """return parse(value: "22");""",
                "tool-name"));

        Assert.Equal(42, positional.Value);
        Assert.Equal(44, named.Value);
    }

    [Fact]
    public async Task JazToolGroup_routes_and_unknown_tool_is_recoverable()
    {
        JazTool add = new(
            "add",
            "Add.",
            [
                new JazParameter("left", "Left."),
                new JazParameter("right", "Right.")
            ],
            static (call, _) => new ValueTask<object?>(
                Convert.ToInt32(call.Arguments["left"]) +
                Convert.ToInt32(call.Arguments["right"])));
        JazToolGroup group = new("math", [add]);
        (CSharpRepl repl, CSharpReplState state) = Repl(
            inputs: new Dictionary<string, object?> { ["math"] = group });

        Return result = Assert.IsType<Return>(
            await repl.ExecuteAsync(state, "return math.add(20, 22);", "group"));
        Continue missing = Assert.IsType<Continue>(
            await repl.ExecuteAsync(state, "return math.missing();", "missing"));

        Assert.Equal(42, result.Value);
        Assert.IsType<KeyNotFoundException>(missing.Exception);
    }

    [Theory]
    [InlineData(ReplExecutionMode.Synchronous, "invoke")]
    [InlineData(ReplExecutionMode.Asynchronous, "ainvoke")]
    public async Task Subinvoke_bindings_support_sync_and_async_modes(
        ReplExecutionMode mode,
        string name)
    {
        InvokeRequest? received = null;
        SubinvokeBinding binding = new(
            name,
            mode,
            (request, _) =>
            {
                received = request;
                return new ValueTask<object?>(request.Inputs["value"]);
            });
        (CSharpRepl repl, CSharpReplState state) = Repl(
            subinvoke: binding,
            mode: mode);
        string call = mode == ReplExecutionMode.Asynchronous
            ? $"return await {name}(value: 42);"
            : $"return {name}(value: 42);";

        Return result = Assert.IsType<Return>(
            await repl.ExecuteAsync(state, call, name));

        Assert.Equal(42, result.Value);
        Assert.Equal(42, received?.Inputs["value"]);
    }

    [Fact]
    public async Task Gather_runs_subinvokes_concurrently_and_preserves_order()
    {
        TaskCompletionSource both = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        int started = 0;
        SubinvokeBinding binding = new(
            "ainvoke",
            ReplExecutionMode.Asynchronous,
            async (request, token) =>
            {
                if (Interlocked.Increment(ref started) == 2)
                {
                    both.TrySetResult();
                }

                await both.Task.WaitAsync(token);
                return Convert.ToInt32(request.Inputs["value"]) * 2;
            });
        (CSharpRepl repl, CSharpReplState state) = Repl(
            subinvoke: binding,
            mode: ReplExecutionMode.Asynchronous);

        Return result = Assert.IsType<Return>(
            await repl.ExecuteAsync(
                state,
                "return await gather(ainvoke(value: 2), ainvoke(value: 3));",
                "gather"));
        IReadOnlyList<object?> values =
            Assert.IsAssignableFrom<IReadOnlyList<object?>>(result.Value);

        Assert.Equal([4, 6], values);
        Assert.Equal(2, started);
    }

    [Fact]
    public async Task Gather_cancels_sibling_when_one_operation_fails()
    {
        TaskCompletionSource siblingStarted = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource siblingCancelled = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        SubinvokeBinding binding = new(
            "ainvoke",
            ReplExecutionMode.Asynchronous,
            async (request, token) =>
            {
                if (Convert.ToBoolean(request.Inputs["fail"]))
                {
                    await siblingStarted.Task.WaitAsync(token);
                    throw new InvalidOperationException("boom");
                }

                siblingStarted.TrySetResult();
                try
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, token);
                }
                catch (OperationCanceledException)
                {
                    siblingCancelled.TrySetResult();
                    throw;
                }

                return null;
            });
        (CSharpRepl repl, CSharpReplState state) = Repl(
            subinvoke: binding,
            mode: ReplExecutionMode.Asynchronous);

        Continue result = Assert.IsType<Continue>(
            await repl.ExecuteAsync(
                state,
                "return await gather(ainvoke(fail: true), ainvoke(fail: false));",
                "cancel"));
        await siblingCancelled.Task.WaitAsync(TimeSpan.FromSeconds(1));

        Assert.IsType<InvalidOperationException>(result.Exception);
        Assert.Contains("boom", result.Output, StringComparison.Ordinal);
    }

    private static (CSharpRepl Repl, CSharpReplState State) Repl(
        CSharpReplOptions? options = null,
        IReadOnlyDictionary<string, object?>? inputs = null,
        SubinvokeBinding? subinvoke = null,
        ReplExecutionMode mode = ReplExecutionMode.Asynchronous)
    {
        CSharpRepl repl = new(options ?? new CSharpReplOptions
        {
            RejectFinishOnPrintedOutput = false
        });
        return (repl, repl.Initialize(TestValues.Initialization(inputs, subinvoke: subinvoke, mode: mode)));
    }
}
