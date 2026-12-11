using System.Text.Json.Nodes;
using Xunit;

namespace Jaz.Tests;

public sealed class ProtocolAndValueRenderingTests
{
    [Theory]
    [InlineData("return 1;", "return 1;")]
    [InlineData("\r\nreturn 1;\n", "return 1;")]
    [InlineData("```csharp\nreturn 1;\n```", "```csharp\nreturn 1;\n```")]
    [InlineData("<analysis>reason</analysis>\n<code>return 1;</code>", "<analysis>reason</analysis>\n<code>return 1;</code>")]
    public void CodeOnlyProtocol_preserves_nonempty_code_verbatim_except_outer_newlines(
        string content,
        string expected)
    {
        CodeOnlyProtocol protocol = new();

        Assert.Equal(expected, protocol.Parse(new LlmResponse(content)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("\r\n\n")]
    public void CodeOnlyProtocol_empty_content_parses_as_empty_code(string? content)
    {
        Assert.Equal(
            string.Empty,
            new CodeOnlyProtocol().Parse(new LlmResponse(content)));
    }

    [Theory]
    [InlineData(1, "0123456789", "[...9 characters omitted...]9")]
    [InlineData(2, "0123456789", "0[...8 characters omitted...]9")]
    [InlineData(5, "0123456789", "01[...5 characters omitted...]789")]
    [InlineData(10, "0123456789", "0123456789")]
    public void Abbreviation_keeps_balanced_head_and_tail(
        int maximum,
        string value,
        string expected)
    {
        Assert.Equal(expected, StringAbbreviator.Abbreviate(value, maximum));
    }

    [Fact]
    public void CodeOnlyProtocol_abbreviates_only_observation_content()
    {
        CodeOnlyProtocol protocol = new(maximumInputLength: 100, maximumObservationLength: 5);

        JazMessage message = protocol.RenderObservation(
            new Continue("abcdefghij"));

        Assert.Equal(MessageRole.User, message.Role);
        Assert.Equal(
            "ab[...5 characters omitted...]hij",
            message.Content);
        Assert.Equal(MessageProvenance.Observation, message.Provenance);
    }

    public static TheoryData<object?, string, string> RenderedValues => new()
    {
        { null, "null", "null" },
        { 42, "int", "42" },
        { true, "bool", "true" },
        { "plain", "string", "plain" },
        { 1.25d, "double", "1.25" },
        { new[] { 1, 2, 3 }, "IEnumerable", "[1, 2, 3]" },
        { new List<string> { "a", "b" }, "IEnumerable", "[a, b]" },
        {
            new Dictionary<string, object?>
            {
                ["answer"] = 42
            },
            "IReadOnlyDictionary<string, object?>",
            "{ answer: 42 }"
        },
        { JsonNode.Parse("""{"a":1}""")!, "JsonNode", """{"a":1}""" }
    };

    [Theory]
    [MemberData(nameof(RenderedValues))]
    public void ValueRenderer_renders_core_values_without_reflection(
        object? value,
        string type,
        string text)
    {
        JazValue rendered = ValueRenderer.Render("value", value);

        Assert.Equal(type, rendered.TypeName);
        Assert.Equal(text, rendered.Text);
    }

    [Theory]
    [InlineData(149.1d, "149.1")]
    [InlineData(0.1f, "0.1")]
    public void ValueRenderer_uses_round_trip_numeric_text(
        object value,
        string expected)
    {
        Assert.Equal(expected, ValueRenderer.RenderText(value));
    }

    [Fact]
    public void ValueRenderer_prefers_IJazDescribable_contract()
    {
        JazValue rendered = ValueRenderer.Render(
            "opaque",
            new DescribedValue());

        Assert.Equal("DescribedValue", rendered.TypeName);
        Assert.Equal("public description", rendered.Text);
    }

    [Fact]
    public void ValueRenderer_renders_tool_and_group_descriptions()
    {
        JazTool tool = new(
            "sum",
            "Add values.",
            [new JazParameter("left", "Left operand")],
            static (call, _) => new ValueTask<object?>(call.Arguments["left"]));
        JazToolGroup group = new("math", [tool]);

        JazValue toolValue = ValueRenderer.Render("tool", tool);
        JazValue groupValue = ValueRenderer.Render("group", group);

        Assert.Equal("JazTool", toolValue.TypeName);
        Assert.Contains("Signature: sum(left)", toolValue.Text, StringComparison.Ordinal);
        Assert.Equal("JazToolGroup", groupValue.TypeName);
        Assert.Contains(tool.Describe(), groupValue.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void ValueRenderer_contains_describer_failures()
    {
        InputRenderException exception = Assert.Throws<InputRenderException>(
            () => ValueRenderer.Render("broken", new ThrowingDescription()));

        Assert.IsType<InvalidOperationException>(exception.InnerException);
        Assert.Contains("broken", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Prompt_initialization_contains_frozen_sections_and_typed_names()
    {
        SubinvokeBinding subinvoke = new(
            "ainvoke",
            ReplExecutionMode.Asynchronous,
            static (_, _) => new ValueTask<object?>((object?)null));
        CodeOnlyProtocol protocol = new();

        IReadOnlyList<JazMessage> messages = protocol.RenderInitial(
            new ProtocolInitialContext(
                new Dictionary<string, object?> { ["answer"] = 42 },
                new Dictionary<string, object?>
                {
                    ["settings"] = new Dictionary<string, object?>
                    {
                        ["mode"] = "safe"
                    }
                },
                "probe REPL",
                "probe history",
                subinvoke,
                ReplExecutionMode.Asynchronous));

        Assert.Equal(2, messages.Count);
        string system = Assert.IsType<string>(messages[0].Content);
        string user = Assert.IsType<string>(messages[1].Content);
        Assert.Contains("<response_format>", system, StringComparison.Ordinal);
        Assert.Contains(PromptTemplates.ResponseFormatV1_0, system, StringComparison.Ordinal);
        Assert.Contains("<repl_spec>", system, StringComparison.Ordinal);
        Assert.Contains("<__history__ type=\"IReadOnlyList<ReplHistoryEntry>\">", system, StringComparison.Ordinal);
        Assert.Contains("<ainvoke type=\"SubinvokeBinding\">", system, StringComparison.Ordinal);
        Assert.Contains("<gather type=\"GatherBinding\">", system, StringComparison.Ordinal);
        Assert.Contains("<settings type=\"IReadOnlyDictionary<string, object?>\">", system, StringComparison.Ordinal);
        Assert.Contains(
            """Call and await `ainvoke(name: value, ...)` to launch a recursive JAZ invocation. Each named argument becomes an input variable of the child. Example: `await ainvoke(prompt: "...", topic: "...")`.""",
            system,
            StringComparison.Ordinal);
        Assert.Contains(
            "Use `await gather(ainvoke(...), ainvoke(...))` for parallel child calls.",
            PromptTemplates.CSharpReplDescriptionV1_0,
            StringComparison.Ordinal);
        Assert.Contains(
            "Never answer with bare text.",
            system,
            StringComparison.Ordinal);
        Assert.Equal(
            """
            <answer type="int">
            42
            </answer>
            The input variable `answer` is available in your REPL with descriptions given above.
            It is not automatically available to `ainvoke()` calls. Pass each value explicitly when a sub-invoke needs it.

            """,
            user);
    }

    private sealed class DescribedValue : IJazDescribable
    {
        public string Describe() => "public description";
    }

    private sealed class ThrowingDescription : IJazDescribable
    {
        public string Describe() => throw new InvalidOperationException("boom");
    }
}
