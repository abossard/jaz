# Glossary

This glossary defines technical terms that sit outside the core ASD-STE100 vocabulary.
Each entry explains how this repository uses the term.

| Term | Definition |
|---|---|
| **Activity Bar** | The vertical icon strip on the left edge of VS Code that opens extension views. |
| **Agent** | A JAZ loop that queries an LLM, runs code in a REPL, and reads output across turns. |
| **AST** | Abstract Syntax Tree. A tree of parsed syntax nodes that `CSharpRepl` evaluates without compiling IL. |
| **ATIF** | Agent Trajectory Interchange Format. A JSON schema (version 1.7) that stores agent steps, metrics, and sub-invocations. |
| **Azure Foundry** | Legacy name for Microsoft Foundry. The CLI backend flag remains `--backend foundry`. |
| **Backend** | An implementation of `ILlm` that sends messages to one model provider (`copilot`, `foundry`, `mock`, or `vscode-lm`). |
| **Backoff** | A delay between retry attempts that grows after each failed request. |
| **Bearer Token** | An HTTP `Authorization` header value that authenticates a caller with Microsoft Entra ID. |
| **Blackboard** | A per-invocation key-value map that hooks use to share data across events. |
| **Breadcrumb** | A clickable path of ancestor nodes (`root > child > leaf`) shown at the top of **JAZ Step Inspector**. |
| **Capture** | Console syntax (`x: int <- prompt` or `int x <- prompt`) that binds the return value of an agent to a REPL variable. |
| **Chat Participant** | A VS Code Chat integration (`@jaz`) that handles user prompts and slash commands inside VS Code Chat. |
| **CLI** | Command-Line Interface. The terminal program `jaz` built from `src/Jaz.Cli`. |
| **CodeOnlyProtocol** | The JAZ protocol that treats the complete assistant message as raw code with no markdown fences or XML tags. |
| **Copilot** | GitHub Copilot. The subscription service reached through `Microsoft.Copilot.SDK` or `vscode.lm`. |
| **CSP** | Content Security Policy. A rule in an HTML header that restricts scripts and network access inside a Webview. |
| **DAG** | Directed Acyclic Graph. The node-and-edge layout that displays parent, recursive, and parallel invocations. |
| **Endpoint** | An HTTPS URL that identifies an Azure Foundry project, model route, or Azure OpenAI deployment. |
| **Entra ID** | Microsoft's identity service used by `Azure.Identity` for keyless authentication. |
| **esbuild** | The JavaScript bundler that compiles the TypeScript extension host and Webview assets. |
| **Extension Host** | The isolated Node.js process inside VS Code that loads and runs extensions. |
| **fsync** | A system call that flushes buffered file writes directly to physical disk. |
| **Gather** | The `gather(...)` REPL function that runs awaitable operations concurrently and returns their results as a list. |
| **GlobAllowlist** | A rule list that matches file paths with ordered glob patterns and `!` negations, defaulting to deny-all. |
| **Hook** | A subclass of `Hook` that observes lifecycle events and returns declarative `HookEffect` instructions. |
| **IL** | Intermediate Language. The bytecode format that .NET compiles when it does not interpret an AST. |
| **Invocation** | One root or nested execution of `AgentLoop` started by `Jaz.Invoke`, `Jaz.InvokeAsync`, `invoke`, or `ainvoke`. |
| **IPC** | Inter-Process Communication. The NDJSON channel over stdin and stdout between VS Code and `jaz --serve-stdio`. |
| **JAZ** | The agent framework in this repository that pairs LLM reasoning with a stateful REPL. |
| **JSON** | JavaScript Object Notation. A text format for structured data serialized with source-generated `System.Text.Json`. |
| **JSON-RPC** | A JSON convention for messages that pairs request identifiers with responses and asynchronous notifications. |
| **JSONL** | JSON Lines. A newline-delimited file format where each line stores one independent JSON record. |
| **LINQ** | Language Integrated Query. Sequence methods in C# such as `Select`, `Where`, `OrderBy`, and `Sum`. |
| **LLM** | Large Language Model. The model service that produces code completions for JAZ turns. |
| **LogOutputChannel** | A structured VS Code output channel (`JAZ Insights`) that supports log levels from trace to error. |
| **Markdown** | A plain-text format that uses simple markers for headings, lists, tables, and code blocks. |
| **Mermaid** | A text notation that renders flowcharts and diagrams inside Markdown blocks. |
| **Microsoft Foundry** | Microsoft's cloud platform that hosts model endpoints and inference deployments for `AzureFoundryLlm`. |
| **NativeAOT** | Ahead-of-Time compilation in .NET 11 that produces a standalone native binary without a JIT compiler. |
| **NDJSON** | Newline-Delimited JSON. One UTF-8 JSON object per line, used on `jaz --serve-stdio`. |
| **Notebook** | A `.jaznb` document in VS Code that mixes Markdown, `csharp`, and `jaz-prompt` cells. |
| **NotebookController** | The VS Code Notebook API component that executes cells in `.jaznb` notebooks and renders outputs. |
| **NuGet** | The .NET package registry that supplies `Microsoft.Copilot.SDK`, `Azure.Identity`, and `xunit.v3`. |
| **Playwright** | A tool for browser automation that drives Chromium to verify Webview rendering and capture screenshots. |
| **Pragma** | A leading comment directive (`// timeout: <seconds>`) that overrides the timeout for one REPL turn. |
| **Prompt** | Natural-language instructions or input values sent to the LLM. |
| **REPL** | Read-Eval-Print Loop. A stateful execution environment (`CSharpRepl`) where variables persist across turns. |
| **Roslyn** | The compiler platform for .NET and C#, which `CSharpRepl` avoids so the binary stays NativeAOT-compatible. |
| **Runtime Catalog** | The static table in `Jaz.Repl` that exposes allowlisted methods and types in C# without reflection. |
| **Sandbox** | In-process permission checks (`GlobAllowlist`, protected inputs, timeouts, and instruction caps) inside `CSharpRepl`. |
| **SDK** | Software Development Kit. A vendor library or toolchain such as the .NET 11 SDK or `Microsoft.Copilot.SDK`. |
| **Session** | One interactive console, notebook, or stdio host run that shares one `CSharpReplState`. |
| **Span** | One tracked operation (`invoke`, `llm_query`, or `repl_exec`) that emits `enter`, `send`, `complete`, and `exit` stages. |
| **Status Bar** | The bottom bar in VS Code that displays the active JAZ backend, model, and Stop button during runs. |
| **Stdio** | Standard input and standard output streams used by `jaz --serve-stdio`. |
| **Sub-invoke** | A nested agent invocation launched from inside a parent REPL turn through `invoke` or `ainvoke`. |
| **Symbolic Link** | A filesystem pointer (`ln -sf`) that lets `PATH` run the published `jaz` binary while keeping its adjacent `runtimes/` folder intact. |
| **Thread** | A `JazThread` instance that keeps conversation messages and REPL state across sequential invocations. |
| **Token** | A sub-word unit billed and counted by an LLM provider (`promptTokens`, `completionTokens`, `cachedTokens`). |
| **Trace** | A recorded sequence of span events stored in `.jsonl` or ATIF v1.7 `.json` format. |
| **Trajectory** | A complete ATIF v1.7 tree of root and sub-invocation steps written by `TrajectoryRecorder`. |
| **Tree View** | A native VS Code sidebar outline (`Call Hierarchy` or `REPL Variables`) powered by `TreeDataProvider`. |
| **VSIX** | The ZIP archive format (`.vsix`) used to package and install a VS Code extension. |
| **Waterfall** | A dense timeline layout in **JAZ Call Graph** that aligns per-call duration bars vertically beneath each row. |
| **Webview** | A sandboxed HTML panel inside VS Code that renders **JAZ Call Graph** or **JAZ Step Inspector**. |
| **WebviewViewProvider** | The VS Code API that hosts **JAZ Step Inspector** as a movable native panel view. |
| **xUnit** | The .NET test framework (`xunit.v3`) that runs parametrized tests in `tests/Jaz.Tests`. |
