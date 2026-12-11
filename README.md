# JAZ (.NET 11)

JAZ is a .NET 11 framework for LLM agents. These agents run in an iterative loop that uses a REPL for C#.
This repository contains the .NET 11 NativeAOT port alongside the original Python reference in `src/jaz/`.

[Website](https://jaz-lang.ai) · [Blog](https://jaz-lang.ai/blog/harness-as-a-language/) · [Discord](https://discord.gg/dBrJmSPW5x) · [X (Twitter)](https://x.com/jaz_lang_ai)

If you use JAZ in research, cite [the paper](https://arxiv.org/abs/2609.26891):

```bibtex
@article{li2026jaz,
  title={Harness as a Language: A Minimalist Agent Framework With Maximal Expressivity},
  author={Li, Zhening and Liu, Joshua and Vukelic, Mateja and Shen, Nicole and Lall, Supriya and Thakur, Amitayush and Zhang, Alex and Khattab, Omar and Light, Jonathan and Solar-Lezama, Armando},
  journal={arXiv preprint arXiv:2609.26891},
  year={2026}
}
```

## Overview

JAZ combines deterministic execution in C# with LLM reasoning.
During an invocation, the model emits raw code in C# under `CodeOnlyProtocol`.
`CSharpRepl` parses and evaluates that code in an isolated AST interpreter without Roslyn or emitting IL at runtime.
The agent reads printed output across turns and exits when it runs `return` or `throw`.

All libraries target `net11.0`, use source-generated `System.Text.Json`, and avoid runtime reflection.
The `jaz` console compiles as a standalone NativeAOT executable.

## Prerequisites

- .NET 11 SDK (`11.0.100`, pinned in `global.json`)
- Node.js 20+ and npm (required only for the VS Code extension in `vscode-jaz/`)
- VS Code or VS Code Insiders (required only for the VS Code extension)
- A GitHub Copilot subscription for `--backend copilot` or `vscode-lm`
- An Azure Foundry or Azure OpenAI endpoint for `--backend foundry`
- No external credentials for `--backend mock`

See `GLOSSARY.md` for definitions of project terms.

## Installation

### Install the .NET 11 NativeAOT CLI (`jaz`)

1. Publish the NativeAOT binary from the repository root (replace `osx-arm64` with `linux-x64` or `osx-x64` on other hosts):

```bash
dotnet publish src/Jaz.Cli/Jaz.Cli.csproj -c Release -r osx-arm64 -p:PublishAot=true
```

2. Create a symbolic link to the published binary inside a directory on your `PATH`.
   Use a symbolic link instead of copying only the binary so `Microsoft.Copilot.SDK` can find its adjacent `runtimes/` directory:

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

2. Install the package into VS Code Insiders (replace `code-insiders` with `code` for stable VS Code):

```bash
code-insiders --install-extension jaz-vscode-0.1.0.vsix --force
```

3. Confirm that the extension is registered:

```bash
code-insiders --list-extensions --show-versions | grep jaz
```

Expected output contains `jaz.jaz-vscode@0.1.0`.
The extension checks repository builds and verified installed NativeAOT binaries before it falls back to the bundled host.
On macOS and Linux, it checks `~/.local/bin/jaz`, `/opt/homebrew/bin/jaz`, and `/usr/local/bin/jaz`.
On Windows, it checks `%USERPROFILE%\.local\bin\jaz.exe` and `%LOCALAPPDATA%\jaz\jaz.exe`.

If no verified NativeAOT binary is available, the extension runs the bundled managed .NET 11 host at `extension/bin/host/jaz.dll`.
This bundled host requires the .NET 11 runtime.
The extension verifies every installed candidate and every `PATH` command by checking `--help` for `--serve-stdio`.
Set `jaz.binaryPath` only when these locations do not contain your desired JAZ CLI.

## Build, Test, and NativeAOT Publish

Run these commands from the repository root:

```bash
# Build all projects in Release mode
dotnet build Jaz.slnx -c Release

# Run the xUnit v3 test suite
dotnet run --project tests/Jaz.Tests/Jaz.Tests.csproj -c Release

# Publish the standalone NativeAOT CLI binary (macOS arm64 example)
dotnet publish src/Jaz.Cli/Jaz.Cli.csproj -c Release -r osx-arm64 -p:PublishAot=true
```

For Linux or Intel macOS, pass `-r linux-x64` or `-r osx-x64` to `dotnet publish`.

## Interactive C# REPL

Start the interactive console with `dotnet run` or the published NativeAOT binary:

```bash
# Offline deterministic mock backend
dotnet run --project src/Jaz.Cli -- --backend mock

# GitHub Copilot backend
dotnet run --project src/Jaz.Cli -- --backend copilot

# Azure Foundry backend
dotnet run --project src/Jaz.Cli -- --backend foundry --endpoint https://<resource>.services.ai.azure.com/api/projects/<project> --model gpt-5-mini

# Standalone NativeAOT binary
src/Jaz.Cli/bin/Release/net11.0/osx-arm64/publish/jaz --backend copilot
```

If an outer Copilot CLI sets `COPILOT_CLI_PATH` to an older standalone binary, unset `COPILOT_CLI_PATH` first.
Then `Microsoft.Copilot.SDK` loads its bundled native runtime next to the executable.

### Modes and Syntax

The interactive console starts in agent mode at `>`.
Your variables persist in one shared `CSharpReplState` across agent turns and direct lines of C#.
`_` holds the last result.

```text
> what is 2 + 2?
> n: int <- how many days are in a leap year?
> int total <- compute 17 * 19
> ?n
> !var doubled = new List<int> { 1, 2, 3 }.Select(x => x * 2).ToList();
cs> string.Join("-", doubled)
cs> !
> /vars
> /steps
> /exit
```

| Input | Action |
|---|---|
| `prompt` | Send a prompt to the active agent on the current `JazThread` |
| `x: int <- prompt` or `int x <- prompt` | Run the prompt with `ReturnType<int>` and bind the result to `x` |
| `x <- prompt` | Run an untyped prompt and bind the result to `x` |
| `?expr` | Evaluate `expr` in `CSharpRepl` and print its agent-facing description |
| `!` or `!code` | Switch between agent mode (`>`) and the mode for C# (`cs>`), and optionally run `code` |
| `% prompt` | Run an agent prompt inside a script file or piped input |

### Slash Commands

| Command | Action |
|---|---|
| `/help` | Show modes, syntax, commands, and the active backend |
| `/backend [copilot\|foundry\|mock]` | Switch the active backend without clearing variables in C# |
| `/model [id]` | List Copilot models or switch the active model |
| `/endpoint [uri]` | Set the Azure Foundry endpoint for the current session |
| `/login [foundry\|copilot]` | Store a Foundry key in `~/.jaz/credentials.json` or check Copilot sign-in |
| `/logout [foundry\|copilot]` | Remove a stored provider key |
| `/vars` | List live variables with their type labels and values |
| `/steps` | Print steps from the last root invocation and its sub-invocations |
| `/copy [n\|code\|steps]` | Copy an answer or step output to the clipboard |
| `/clear` | Start a new conversation and keep live variables in C# |
| `/load [id]` | Load a saved JSONL session into `prev`, `prev2`, and later names |
| `/sessions` | List saved sessions from `~/.jaz/sessions/` |
| `/exit` | Flush the session log and exit |

### CLI Options

```text
Usage: jaz [options] [script-file]
       jaz -c <input>

Options:
  --backend copilot|foundry|mock
  --model <id>              --endpoint <uri>
  --api-key <value>          --max-cost <decimal>
  --max-iterations <int>     --plain
  --no-save                  -h, --help
```

In script files and piped input, bare lines run as C#, `%` lines run as agent prompts, and `<-` lines bind captures.
Every session writes JSONL records to `~/.jaz/sessions/` unless you pass `--no-save`.
The CLI never writes API keys or bearer tokens to session logs or settings files.

## Backends

### GitHub Copilot (`Jaz.Backends.Copilot`)

`GitHubCopilotLlm` uses `Microsoft.Copilot.SDK` `2.0.11` with `CopilotClientMode.Empty`, `AvailableTools = []`, and a replaced system message.
JAZ owns the agent loop, prompt history, and the REPL for C#. Copilot provides model completions billed to GitHub AI credits.
The CLI defaults the Copilot model to `auto`, and `/model` queries the live account catalog.

### Azure Foundry (`Jaz.Backends.Foundry`)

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

### Mock (`Jaz.Core`)

`MockLlm` returns deterministic completions from a sync or async delegate for tests and offline REPL runs.

## Library Usage

Configure `Jaz` globally or within an `AsyncLocal` override:

```csharp
using Jaz;

Jaz.Configure(new JazConfig(
    new GitHubCopilotLlm("auto"),
    new CSharpRepl(),
    new CodeOnlyProtocol()));

int factorial = await Jaz.InvokeAsync(
    new ReturnType<int>(),
    new InvokeRequest(new Dictionary<string, object?>
    {
        ["task"] = "Calculate the factorial of 10"
    }));
```

Use `ConfigOverride`, `JazScope`, and hooks inside `using` blocks:

```csharp
using Jaz;

using var budget = new BudgetPool(maximumCostUsd: 0.50m, maximumCalls: 20).Activate();
using var limits = new IterationLimit(maximum: 15).Activate();
using var depth = new RecursionLimit(maximumDepth: 2).Activate();

object? answer = await Jaz.InvokeAsync(
    new InvokeRequest(new Dictionary<string, object?>
    {
        ["task"] = "Compute the sum of squares from 1 to 10"
    }));
```

## Architecture

```text
Jaz.slnx
├── src/Jaz.Core/              # Config, Scope, AgentLoop, Thread, Protocol, LlmBase, Hooks, Storage
├── src/Jaz.Repl/              # NativeAOT C# lexer, parser, AST evaluator, runtime catalog, file sandbox
├── src/Jaz.Backends.Copilot/  # GitHubCopilotLlm on Microsoft.Copilot.SDK
├── src/Jaz.Backends.Foundry/  # AzureFoundryLlm on HttpClient + Azure.Identity + source-gen JSON
├── src/Jaz.Cli/               # NativeAOT interactive C# REPL executable (`jaz`)
├── tests/Jaz.Tests/           # xUnit v3 parametrized test suite
└── src/jaz/                   # Original Python reference implementation
```

### Core Capabilities

- **Sandboxed REPL for C#**: Supports variables, operators, strings, loops, `switch`, `try`/`catch`/`finally`, local functions, lambdas, LINQ, `Math`, `JsonNode`, `Regex`, `DateTime`, `JazTool`/`JazToolGroup`, and `invoke`/`ainvoke`/`gather`.
- **Fail-closed security**: File reads and writes default to deny-all via `GlobAllowlist`. Initial inputs stay protected until a hook drops them. Wall-clock timeouts and instruction caps guard every turn.
- **Hook pipeline**: `Invoke`, `LlmQuery`, and `ReplExec` emit `Enter`, `Send`, `Complete`, and `Exit` events with declarative effects and per-invoke blackboards.
- **Built-in hooks**: `ReturnType<T>`, `ValidateReturn<T>`, `ValidateReplCode`, `BudgetPool`, `IterationLimit`, `RecursionLimit`, `BudgetForcing`, `ContextWindowWarning`, `PrintLogger`, `FileLogger`, `TrajectoryRecorder` (ATIF v1.7), `TrajectoryReplay`, and `MetadataHook`.

## Original Python Reference

The original Python `jaz-lang` package remains untouched under `src/jaz/` with `pyproject.toml`, `install.sh`, and `install.ps1`.

## License

See the `LICENSE` file.
