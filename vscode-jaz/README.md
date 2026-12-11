# JAZ for VS Code

JAZ for VS Code runs the JAZ agent runtime and shares a REPL for C# inside VS Code.

## Start a session

1. Open the **JAZ** view from the Activity Bar.
2. Open or create a `.jaznb` notebook.
3. Run a `csharp` cell or a `jaz-prompt` cell.
4. Select a call in the call graph or call tree.
5. Read the call in **JAZ Step Inspector**.
6. Read model traffic in **JAZ Wire & Raw Trace**.

On the first view activation, JAZ opens a notebook in Editor Group 1.
JAZ opens **JAZ Call Graph** beside the notebook.
JAZ then opens **JAZ Step Inspector** below the call graph.
You can move or resize both editor panels.

## Use a notebook

A `csharp` cell runs C# in the shared REPL state.

```csharp
var values = new List<int> { 18, 42, 310, 540 };
return values.Average();
```

A `jaz-prompt` cell asks the active model to run the JAZ agent loop.

```text
slowCount: int <- Count the values above 100 and return an integer.
```

Use `?expr` to inspect a variable or expression.

```text
?values
```

The notebook keeps REPL variables for later cells.
The agent uses the same variables.

## Use the call graph

The call graph shows a dense tree or a spatial graph.
Press `t` to show the tree.
Press `g` to show the graph.
Press `v` to switch views.
These keys do not run while a text field has focus.

Both views keep the selected call.
The graph expands hidden parent calls, centers the selected call, and zooms the call into view.
The tree expands parent calls and scrolls the selected row to the center.

The call graph also provides search, error filters, retry filters, and match navigation.
Press `/` to focus the search field.
Press `j` or `k` to move the selection.
Press `e` to move to the next error.
Press `Enter` to open the selected call in the step inspector.

## Inspect a call

**JAZ Step Inspector** shows the call status, model, duration, token count, cost, and execution steps.
It shows prompts, model responses, C# code, REPL output, return values, retries, and errors.

The identifier bar includes these copy actions:

- `Session`
- `Request`
- `Invoke ID`
- `Parent ID`
- `Step`

Select a copy pill to copy its value.
The pill shows `Copied` for 1.5 seconds.
Select **Copy Debug Ref** to copy a compact JSON reference for the selected call.

Call Hierarchy also provides **Copy Invoke ID** and **Copy Debug Ref** commands in each call menu.

## Read wire traffic

**JAZ Wire & Raw Trace** opens in the Bottom Panel.
The **Wire Messages** tab shows each model turn.
Each turn shows its identifiers, model, token counts, duration, and status.
Each turn also shows the request messages, the model response, retries, and the REPL output.

The **Raw Trace** tab shows structured trace events.
Expand an event to read or copy its JSON payload.

Use these controls:

- Select **Selected Node** or **All Calls**.
- Select **All**, **LLM**, **REPL**, or **Errors**.
- Enter text in the search field.
- Select **Copy** to copy the current view.
- Select **Export** to save the current scope.

Run **JAZ: Export Trace / Wire Log** to select one of these formats:

- `.jsonl` for the raw NDJSON event stream
- `.atif.json` for an ATIF v1.7 trajectory
- `.messages.json` for messages sent between the model and JAZ

The extension keeps at most 5,000 raw events for one session.
Clear the call graph to start a new session identifier.

## Use Chat

Use `@jaz` in VS Code Chat to share the state of the notebook REPL.

- `/eval <code>` runs C# in the live REPL.
- `/vars` lists live REPL variables.
- `/clear` clears the conversation and keeps live REPL variables.
- `/trace` opens **JAZ Call Graph**.
- `/backend [name] [model]` shows or changes the backend and model.
- `/help` shows the available commands.

## Select a backend

Select the Status Bar item or run **JAZ: Select Backend / Model**.

- `vscode-lm` uses the VS Code language model API.
- `copilot` uses the GitHub Copilot SDK through the JAZ CLI.
- `foundry` uses a Microsoft Foundry or Azure OpenAI endpoint with Microsoft Entra ID or an API key.
- `mock` runs an offline test responder.

## Build and test

Run these commands from this directory:

```text
npx tsc --noEmit
npm run build
npm run test:unit
npm run package
npm run test:integration
npm run test:visual
```
