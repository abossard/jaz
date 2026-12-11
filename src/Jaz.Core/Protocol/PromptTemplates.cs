using System.Text;

namespace Jaz;

public static class PromptTemplates
{
    public const string Version = "1.0";

    public const string ResponseFormatV1_0 =
        """
        Respond with C# code only. The response is executed as C# REPL source verbatim.
        Do not use fences, XML, prose, or comments around the code.
        Never answer with bare text. To answer with text, Markdown, or a diagram, return a C# string literal.
        Use `return "short text";` for one line.
        Use a C# raw string literal that starts and ends with three double quotes for several lines or quoted text.
        Put Markdown fences inside that raw string. Never place a fence around the C# response.
        """;

    public const string SystemV1_0 =
        """
        You are in a multiturn C# REPL session.

        <response_format>
        {{response_format_description}}
        </response_format>

        <repl_spec>
        {{repl_description}}
        </repl_spec>{{history_section}}{{subinvoke_section}}{{gather_section}}{{scope_section}}
        """;

    public const string UserV1_0 =
        """
        {{input_blocks}}{{input_names}}{{subinvoke_rule}}
        """;

    public const string CSharpReplDescriptionV1_0 =
        """
        ## C# REPL specification

        - Your response contains C# statements and expressions accepted by this REPL.
        - The REPL shows printed output and recoverable errors in the next iteration. The caller does not see that output.
        - The REPL state persists. A variable assigned in one iteration is available in later iterations.
        - Use `return <value>;` only when no next step remains. Returning delivers the value to the caller and ends the session.
        - Do not print and return in one iteration. Print intermediate output when you must observe it before the next step.
        - Use `throw new Exception("<reason>");` only when the requested task is impossible.
        - The REPL shows the value of a final expression statement when the script prints nothing. To inspect another value, print it with `Console.WriteLine(value)`.
        - Collections print as `[a, b, c]` in `Console.WriteLine`, `print`, interpolated strings, and string concatenation.
        - Variables from earlier REPL cells remain available by name. The caller sends a compact summary of their names, types, and values.
        - Start each sub-invoke with named arguments, for example `await ainvoke(prompt: "...", topic: "...")`. Each argument becomes a child input.
        - Do not pass `new { }` anonymous objects to a sub-invoke. Use `await gather(ainvoke(...), ainvoke(...))` for parallel child calls.
        - When a sub-invoke must only answer, tell it to return a C# string and never start more sub-invokes.
        - Use only names, types, members, and operations exposed by the configured REPL catalog.
        - Do not inspect runtime metadata, emit code, load assemblies, or use unrestricted file access.
        - Keep each iteration to the immediate next step. Write no code after output that you need to inspect.

        ## Workflow

        The first user message contains the caller's request. Before the first iteration, choose the
        workflow that answers it.

        - For a direct answer, return a hard-coded C# string or value.
        - For direct computation, compute the value and then return it.
        - For any other request, use a multi-step agentic workflow.

        A multi-step workflow takes small increments. Print the intermediate value when the next
        decision depends on it, stop after that print, and continue after you inspect the observation.
        Do not suppress errors with broad `try`/`catch` blocks. Let a tool or REPL error reach the
        observation so that the next iteration can correct it.

        For a non-final iteration:

            <C# code for the immediate next step>
            Console.WriteLine(<intermediate output>);
            // STOP HERE

        Return only after the immediate step is complete and nothing else remains:

            <C# code for the last step>
            return <final result>;
        """;

    public static string RenderSystem(
        string responseFormatDescription,
        string replDescription,
        string? historyDescription,
        SubinvokeBinding? subinvoke,
        IReadOnlyDictionary<string, object?> scope,
        bool includeGather = false)
    {
        StringBuilder history = new();
        if (historyDescription is not null)
        {
            history.AppendLine().AppendLine();
            history.AppendLine("You have access to the `__history__` variable.");
            history.Append("<__history__ type=\"IReadOnlyList<ReplHistoryEntry>\">");
            history.AppendLine();
            history.AppendLine(historyDescription);
            history.Append("</__history__>");
        }

        StringBuilder subinvokeSection = new();
        if (subinvoke is not null)
        {
            subinvokeSection.AppendLine().AppendLine();
            subinvokeSection.AppendLine($"To launch a sub-invoke, call `{subinvoke.Name}` as described below.");
            subinvokeSection.Append($"<{subinvoke.Name} type=\"SubinvokeBinding\">");
            subinvokeSection.AppendLine();
            subinvokeSection.AppendLine(subinvoke.Description);
            subinvokeSection.Append($"</{subinvoke.Name}>");
        }

        StringBuilder gatherSection = new();
        if (includeGather)
        {
            gatherSection.AppendLine().AppendLine();
            gatherSection.AppendLine("Use `gather` to run asynchronous sub-invokes or tools concurrently.");
            gatherSection.AppendLine("<gather type=\"GatherBinding\">");
            gatherSection.AppendLine("Pass the admitted asynchronous operations and await their combined results.");
            gatherSection.Append("</gather>");
        }

        string scopeSection = RenderVariables(scope, isScope: true, subinvoke?.Name);
        return SystemV1_0
            .Replace("{{response_format_description}}", responseFormatDescription, StringComparison.Ordinal)
            .Replace("{{repl_description}}", replDescription, StringComparison.Ordinal)
            .Replace("{{history_section}}", history.ToString(), StringComparison.Ordinal)
            .Replace("{{subinvoke_section}}", subinvokeSection.ToString(), StringComparison.Ordinal)
            .Replace("{{gather_section}}", gatherSection.ToString(), StringComparison.Ordinal)
            .Replace("{{scope_section}}", scopeSection, StringComparison.Ordinal);
    }

    public static string RenderUser(
        IReadOnlyDictionary<string, object?> inputs,
        string? subinvokeName,
        int maximumLength = StringAbbreviator.DefaultMaximumLength)
    {
        List<string> names = [];
        StringBuilder blocks = new();
        foreach (KeyValuePair<string, object?> input in inputs)
        {
            JazValue rendered = ValueRenderer.Render(input.Key, input.Value);
            string value = StringAbbreviator.Abbreviate(rendered.Text, maximumLength);
            blocks.Append('<').Append(rendered.Name).Append(" type=\"").Append(rendered.TypeName).AppendLine("\">");
            blocks.AppendLine(value);
            blocks.Append("</").Append(rendered.Name).AppendLine(">");
            names.Add(rendered.Name);
        }

        StringBuilder sentence = new();
        if (names.Count > 0)
        {
            sentence.AppendLine();
            bool plural = names.Count > 1;
            sentence.Append("The input variable").Append(plural ? "s " : " ");
            sentence.Append('`').Append(string.Join("`, `", names)).Append('`');
            sentence.Append(plural ? " are" : " is").AppendLine(" available in your REPL with descriptions given above.");
        }

        StringBuilder subinvokeRule = new();
        if (names.Count > 0 && subinvokeName is not null)
        {
            bool plural = names.Count > 1;
            subinvokeRule.Append(plural ? "They are" : "It is")
                .Append(" not automatically available to `")
                .Append(subinvokeName)
                .AppendLine("()` calls. Pass each value explicitly when a sub-invoke needs it.");
        }

        return UserV1_0
            .Replace("{{input_blocks}}", blocks.ToString().TrimEnd(), StringComparison.Ordinal)
            .Replace("{{input_names}}", sentence.ToString(), StringComparison.Ordinal)
            .Replace("{{subinvoke_rule}}", subinvokeRule.ToString(), StringComparison.Ordinal);
    }

    private static string RenderVariables(
        IReadOnlyDictionary<string, object?> variables,
        bool isScope,
        string? subinvokeName)
    {
        if (variables.Count == 0)
        {
            return string.Empty;
        }

        List<string> names = [];
        StringBuilder text = new();
        text.AppendLine().AppendLine();
        foreach (KeyValuePair<string, object?> variable in variables)
        {
            JazValue rendered = ValueRenderer.Render(variable.Key, variable.Value);
            text.Append('<').Append(rendered.Name).Append(" type=\"").Append(rendered.TypeName).AppendLine("\">");
            text.AppendLine(StringAbbreviator.Abbreviate(rendered.Text));
            text.Append("</").Append(rendered.Name).AppendLine(">");
            names.Add(rendered.Name);
        }

        bool plural = names.Count > 1;
        text.AppendLine();
        text.Append("The scoped variable").Append(plural ? "s " : " ");
        text.Append('`').Append(string.Join("`, `", names)).Append('`');
        text.Append(plural ? " are" : " is").Append(" available in your REPL with descriptions given above.");
        if (subinvokeName is not null)
        {
            text.Append(' ');
            text.Append(plural ? "They are" : "It is").Append(" also available to every `").Append(subinvokeName)
                .Append("()` call, so do not pass ").Append(plural ? "them" : "it").AppendLine(" explicitly.");
        }

        return text.ToString();
    }
}
