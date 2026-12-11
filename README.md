<p align="center">
  <img src="docs/images/hero-banner.png" alt="JAZ for .NET 11 banner" width="100%" />
</p>

# JAZ for .NET 11

**Iterative agents that write and run C# inside a sandboxed NativeAOT REPL, built for Microsoft Foundry, GitHub Copilot, and Visual Studio Code.**

This repository is an independent .NET 11 port of [jaz-lang/jaz](https://github.com/jaz-lang/jaz) under the Apache-2.0 license.
It is not an official Microsoft or GitHub product.
The original Python reference stays unchanged in `src/jaz/`.

[Upstream Website](https://jaz-lang.ai) · [Paper](https://arxiv.org/abs/2609.26891) · [Tutorial Notebook](examples/jaz-tutorial.jaznb) · [Recorded Replay Trace](examples/jaz-tutorial-trace.jsonl) · [Glossary](GLOSSARY.md)

---

## Try It Locally First

Run an offline agent turn with no API key or cloud account:

```bash
dotnet run --project src/Jaz.Cli -- --backend mock --plain --no-save -c "int x <- compute 6 * 7"
```

Expected output is `x = 42`.
Open [examples/jaz-tutorial-trace.jsonl](examples/jaz-tutorial-trace.jsonl) with **JAZ: Open Trace** in VS Code to inspect a real tutorial run offline.

---

## Built for the .NET and Azure Developer Stack

| Capability | What JAZ Provides |
|---|---|
| **NativeAOT Runtime for C#** | `CSharpRepl` parses and evaluates C# in an isolated AST interpreter with an allowlisted catalog. It uses no Roslyn compiler and emits no IL at runtime. |
| **Recursive Parallel Fan-Out** | Agents call `await gather(ainvoke(...), ainvoke(...))` to split work across parallel child invocations while `RecursionLimit` and `BudgetPool` enforce bounds. |
| **Microsoft Foundry & Entra ID** | `AzureFoundryLlm` supports Foundry project, OpenAI v1, models, and Azure OpenAI deployment routes with keyless `DefaultAzureCredential` authentication. |
| **GitHub Copilot Native** | Run completions through `Microsoft.Copilot.SDK` in the CLI or bridge directly through `vscode.lm` inside Visual Studio Code. |
| **VS Code Observability** | Work in `.jaznb` notebooks alongside **JAZ Call Graph**, **JAZ Step Inspector**, **JAZ Wire & Raw Trace**, `@jaz` Chat, and ATIF v1.7 replay. |
| **Fail-Closed Safety** | `GlobAllowlist` denies file reads and writes by default. Protected inputs, wall-clock timeouts, and instruction caps guard every turn. |

---

## See It Run: The Interactive Tutorial Notebook

The managed tutorial at [examples/jaz-tutorial.jaznb](examples/jaz-tutorial.jaznb) walks through eight workflows in one live session: stateful LINQ, `?expr` inspection, typed captures, Mermaid diagram generation, depth-3 `gather` map-reduce, generator-critic refinement, parallel model judging, and sandbox verification.

### 1. Mix C# Cells, Typed Captures, and Recursive Agents in `.jaznb`

Variables created in `csharp` cells persist across `jaz-prompt` cells in one shared `CSharpReplState`.
The image below renders selected cells and recorded outputs from [examples/jaz-tutorial-trace.jsonl](examples/jaz-tutorial-trace.jsonl) (14 executed cells, 0 failed cells, `claude-haiku-5.5` on the NativeAOT `jaz` host).

<p align="center">
  <img src="docs/images/tutorial-notebook.png" alt="JAZ interactive tutorial notebook showing C# LINQ execution, ?slowRequests inspection, p95Estimate typed capture, depth-3 auditReport gather output, and sandboxed File.ReadAllText denial" width="100%" />
</p>

### 2. Trace Every Root, Recursive, and Parallel `gather` Call

**JAZ Call Graph** opens beside your notebook and streams every `Invoke`, `LlmQuery`, and `ReplExec` span as it executes.
Its dense waterfall shows parallel `gather` badges, token totals, timing bars, error roll-ups, and one-key switching between **Tree** (`t`) and **Graph** (`g`) views while keeping focus on the selected node.

<p align="center">
  <img src="docs/images/tutorial-call-tree.png" alt="JAZ Call Graph Tree waterfall displaying 24 tutorial calls at depth 3 with gather x3, gather x2, polishedPitch refinement loop, token counts, and duration bars" width="100%" />
</p>

### 3. Drill Down Without Losing Context

**JAZ Step Inspector** docks natively below **JAZ Call Graph** (or floats to a second display).
Select any node to read its ancestor breadcrumb, jump to parent or parallel child calls, inspect collapsible steps, and copy unique `Session`, `Request`, `Invoke ID`, `Parent ID`, or `Debug Ref` values.

<p align="center">
  <img src="docs/images/tutorial-step-inspector.png" alt="JAZ Step Inspector displaying the depth-2 performance review node with ancestor breadcrumb, copyable investigation identifiers, child links, prompt, and return value" width="100%" />
</p>

### 4. Inspect Exact Wire Messages and Export Raw Traces

**JAZ Wire & Raw Trace** sits in the VS Code Bottom Panel.
Use **Wire Messages** to read prompts sent to the LLM, raw replies, and REPL output.
Use **Raw Trace** to browse live NDJSON events, then copy or export to `.jsonl`, `.atif.json`, or `.messages.json`.

<p align="center">
  <img src="docs/images/tutorial-wire-trace.png" alt="JAZ Wire and Raw Trace bottom panel showing Request to LLM, Response from LLM, copyable identifiers, and Copy and Export controls" width="100%" />
</p>

To regenerate all visuals in `docs/images/` offline from the committed trace, run `cd vscode-jaz && npm run generate:visuals`.

---

## How JAZ Works

```mermaid
flowchart LR
    DEV["VS Code Notebook (.jaznb)<br/>or CLI Console"] -->|NDJSON stdio| HOST["NativeAOT JAZ Host<br/>jaz --serve-stdio"]
    HOST --> LOOP["AgentLoop<br/>CodeOnlyProtocol + Hooks"]
    LOOP -->|Messages| LLM["Backend<br/>Microsoft Foundry / Copilot / vscode.lm"]
    LLM -->|C# Source| REPL["CSharpRepl<br/>AST Interpreter + GlobAllowlist"]
    REPL -->|stdout / return| LOOP
    REPL -.->|gather + ainvoke| LOOP
    HOST -->|Live Events| UI["Call Graph + Step Inspector<br/>+ Wire & Raw Trace"]

    style DEV fill:#131c2e,stroke:#0078d4,color:#f0f6fc
    style HOST fill:#131c2e,stroke:#50e6ff,color:#f0f6fc
    style LOOP fill:#131c2e,stroke:#818cf8,color:#f0f6fc
    style LLM fill:#131c2e,stroke:#22c55e,color:#f0f6fc
    style REPL fill:#131c2e,stroke:#fbbf24,color:#f0f6fc
    style UI fill:#131c2e,stroke:#38bdf8,color:#f0f6fc
```

---

## Prerequisites

- .NET 11 SDK (`11.0.100`, pinned in `global.json`)
- Node.js 20+ and npm (required only for `vscode-jaz/`)
- Visual Studio Code or Visual Studio Code Insiders (required only for `vscode-jaz/`)
- A GitHub Copilot subscription for `--backend copilot` or `vscode-lm`
- A Microsoft Foundry or Azure OpenAI endpoint for `--backend foundry`
- No external credentials for `--backend mock`

See [GLOSSARY.md](GLOSSARY.md) for definitions of technical terms used in this repository.

---

## Installation

### Install the .NET 11 NativeAOT CLI (`jaz`)

1. Publish the NativeAOT binary from the repository root (replace `osx-arm64` with `linux-x64` or `osx-x64` on other hosts):

```bash
dotnet publish src/Jaz.Cli/Jaz.Cli.csproj -c Release -r osx-arm64 -p:PublishAot=true
```

2. Create a symbolic link to the published binary inside a directory on your `PATH`.
   Use a symbolic link instead of copying only the binary so `Microsoft.Copilot.SDK` finds its adjacent `runtimes/` directory:

```bash
mkdir -p ~/.local/bin
ln -sf "$(pwd)/src/Jaz.Cli/bin/Release/net11.0/osx-arm64/publish/jaz" ~/.local/bin/jaz
```

3. Verify the installation:

```bash
jaz --backend mock --plain --no-save -c "int x <- compute 6 * 7"
```

Expected output is `x = 42`.
To verify GitHub Copilot sign-in, run:

```bash
env -u COPILOT_CLI_PATH jaz --backend copilot --plain --no-save -c "/model"
```

### Install the VS Code Extension (`vscode-jaz`)

1. Build and package the `.vsix` archive:

```bash
cd vscode-jaz
npm ci
npm run build
npm run package
```

2. Install the package into Visual Studio Code Insiders (replace `code-insiders` with `code` for stable VS Code):

```bash
code-insiders --install-extension jaz-vscode-0.1.0.vsix --force
```

3. Confirm that the extension is registered:

```bash
code-insiders --list-extensions --show-versions | grep jaz
```

Expected output contains `jaz.jaz-vscode@0.1.0`.
The extension checks repository builds and verified installed NativeAOT binaries before it uses the bundled host.
On macOS and Linux, it checks `~/.local/bin/jaz`, `/opt/homebrew/bin/jaz`, and `/usr/local/bin/jaz`.
On Windows, it checks `%USERPROFILE%\.local\bin\jaz.exe` and `%LOCALAPPDATA%\jaz\jaz.exe`.

If no verified NativeAOT binary is available, the extension runs the bundled managed .NET 11 host at `extension/bin/host/jaz.dll`.
This bundled host requires the .NET 11 runtime.
The extension checks every installed candidate and every `PATH` command for `--serve-stdio` support.
Set `jaz.binaryPath` only when these locations do not contain your desired JAZ CLI.

---

## Backends

### Microsoft Foundry (`Jaz.Backends.Foundry`)

`AzureFoundryLlm` uses `HttpClient`, source-generated `System.Text.Json`, and `Azure.Identity` `1.21.0`.
The default model is `gpt-5-mini`.

Supported endpoint shapes:

- Foundry project: `https://<resource>.services.ai.azure.com/api/projects/<project>`
- Foundry OpenAI v1: `https://<resource>.services.ai.azure.com/openai/v1`
- Foundry models: `https://<resource>.services.ai.azure.com/models`
- Azure OpenAI deployment: `https://<resource>.openai.azure.com/openai/deployments/<deployment>/chat/completions`

Authentication checks these sources in order for every request:

1. An explicit `TokenCredential` passed to `AzureFoundryOptions`
2. An explicit `ApiKey` passed to `AzureFoundryOptions` or `--api-key`
3. `AZURE_AI_FOUNDRY_API_KEY`, then `AZURE_OPENAI_API_KEY`
4. `~/.jaz/credentials.json` under the `foundry` provider
5. `DefaultAzureCredential` from `Azure.Identity`

When `--endpoint` is absent, the CLI checks `FOUNDRY_PROJECT_ENDPOINT`, `AZURE_AI_FOUNDRY_ENDPOINT`, and `AZURE_OPENAI_ENDPOINT`.

### GitHub Copilot (`Jaz.Backends.Copilot`)

`GitHubCopilotLlm` uses `Microsoft.Copilot.SDK` `2.0.11` with `CopilotClientMode.Empty`, `AvailableTools = []`, and a replaced system message.
JAZ owns the agent loop, prompt history, and REPL.
Copilot provides model completions billed to GitHub AI credits.
The CLI defaults the Copilot model to `auto`, and `/model` queries the live account catalog.

### Mock (`Jaz.Core`)

`MockLlm` returns deterministic completions from a sync or async delegate for tests and offline REPL runs.

---

## Interactive Console

Start the console with `jaz` or `dotnet run`:

```bash
# Offline deterministic mock backend
jaz --backend mock

# GitHub Copilot backend
env -u COPILOT_CLI_PATH jaz --backend copilot

# Microsoft Foundry backend
jaz --backend foundry --endpoint https://<resource>.services.ai.azure.com/api/projects/<project> --model gpt-5-mini
```

| Input | Action |
|---|---|
| `prompt` | Send a prompt to the active agent on the current `JazThread` |
| `x: int <- prompt` or `int x <- prompt` | Run the prompt with `ReturnType<int>` and bind the result to `x` |
| `x <- prompt` | Run an untyped prompt and bind the result to `x` |
| `?expr` | Evaluate `expr` in `CSharpRepl` and print its agent-facing description |
| `!` or `!code` | Switch between agent mode (`>`) and C# (`cs>`), and optionally run `code` |
| `% prompt` | Run an agent prompt inside a script file or piped input |

Slash commands include `/help`, `/backend [copilot|foundry|mock]`, `/model [id]`, `/endpoint [uri]`, `/login`, `/logout`, `/vars`, `/steps`, `/copy`, `/clear`, `/load [id]`, `/sessions`, and `/exit`.
Every session writes JSONL records to `~/.jaz/sessions/` unless you pass `--no-save`.
The CLI never writes API keys or bearer tokens to session logs or settings files.

---

## Library Usage in .NET 11

Configure JAZ globally or inside a scoped `ConfigOverride`:

```csharp
using Jaz;

Jaz.Jaz.Configure(new JazConfig(
    new AzureFoundryLlm(new Uri(foundryEndpoint), "gpt-5-mini"),
    new CSharpRepl(),
    new CodeOnlyProtocol()));

using var budget = new BudgetPool(maximumCostUsd: 0.50m, maximumCalls: 20).Activate();
using var limits = new IterationLimit(maximum: 15).Activate();
using var depth = new RecursionLimit(maximumDepth: 3).Activate();

int factorial = await Jaz.Jaz.InvokeAsync(
    new ReturnType<int>(),
    new InvokeRequest(new Dictionary<string, object?>
    {
        ["task"] = "Calculate the factorial of 10"
    }));
```

---

## Repository Layout

```text
Jaz.slnx
├── src/Jaz.Core/              # Config, Scope, AgentLoop, Thread, Protocol, LlmBase, Hooks, Storage
├── src/Jaz.Repl/              # NativeAOT C# lexer, parser, AST evaluator, runtime catalog, file sandbox
├── src/Jaz.Backends.Copilot/  # GitHubCopilotLlm on Microsoft.Copilot.SDK
├── src/Jaz.Backends.Foundry/  # AzureFoundryLlm on HttpClient + Azure.Identity + source-gen JSON
├── src/Jaz.Cli/               # NativeAOT interactive console and NDJSON stdio host (`jaz`)
├── tests/Jaz.Tests/           # xUnit v3 parametrized unit and end-to-end tests
├── vscode-jaz/                # Native VS Code extension (.jaznb, @jaz, Call Graph, Step Inspector, Wire Trace)
├── examples/                  # Tutorial notebook (`jaz-tutorial.jaznb`) and recorded replay trace
├── docs/images/               # Reproducible brochure visuals and provenance manifest
└── src/jaz/                   # Original Python reference implementation
```

## Build and Test

Run these commands from the repository root:

```bash
# Build and test all .NET 11 projects
dotnet build Jaz.slnx -c Release
dotnet run --project tests/Jaz.Tests/Jaz.Tests.csproj -c Release --no-build

# Build and test the VS Code extension
cd vscode-jaz
npx tsc --noEmit
npm run build
npm run test:unit
npm run test:integration
npm run test:visual
```

---

## Research Citation and License

This repository builds on the JAZ research framework.
If you use JAZ in research, cite [the paper](https://arxiv.org/abs/2609.26891):

```bibtex
@article{li2026jaz,
  title={Harness as a Language: A Minimalist Agent Framework With Maximal Expressivity},
  author={Li, Zhening and Liu, Joshua and Vukelic, Mateja and Shen, Nicole and Lall, Supriya and Thakur, Amitayush and Zhang, Alex and Khattab, Omar and Light, Jonathan and Solar-Lezama, Armando},
  journal={arXiv preprint arXiv:2609.26891},
  year={2026}
}
```

The original Python `jaz-lang` package remains untouched under `src/jaz/` with `pyproject.toml`, `install.sh`, and `install.ps1`.
See the `LICENSE` file (Apache-2.0).
