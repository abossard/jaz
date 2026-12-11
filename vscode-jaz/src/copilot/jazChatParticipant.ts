import * as vscode from "vscode";
import type { JazHostClient } from "../host/jazHostClient.js";
import type { CallGraphState, JazBackendKind, JazTraceEvent } from "../protocol/types.js";

export function registerJazChatParticipant(
  extensionUri: vscode.Uri,
  host: JazHostClient,
  getGraphState: () => CallGraphState,
  onVariablesChanged: () => void,
  openCallGraph: () => void
): vscode.Disposable {
  const handler: vscode.ChatRequestHandler = async (
    request,
    _context,
    stream,
    token
  ): Promise<vscode.ChatResult> => {
    const command = request.command?.toLowerCase();

    if (command === "eval") {
      const code = request.prompt.trim();
      if (!code) {
        stream.markdown("Provide C# code after `/eval`. Example: `/eval var x = 6 * 7; return x;`");
        return {};
      }
      stream.progress("Evaluating C# in persistent JAZ REPL...");
      const res = await host.executeCSharp({ code }, token);
      if (res.stdout.length > 0) {
        stream.markdown(`\`\`\`text\n${res.stdout}\n\`\`\`\n`);
      }
      if (res.error) {
        stream.markdown(`**Error:** \`${res.error}\``);
      } else if (res.value !== undefined) {
        stream.markdown(`**Result** \`(${res.typeName ?? "object"})\`: \`${res.value}\` _(${res.durationMs.toFixed(1)} ms)_`);
      } else {
        stream.markdown(`Completed in ${res.durationMs.toFixed(1)} ms.`);
      }
      onVariablesChanged();
      return {};
    }

    if (command === "vars") {
      const res = await host.listVars(240);
      if (res.variables.length === 0) {
        stream.markdown("No live variables in the C# REPL yet.");
        return {};
      }
      const lines = res.variables.map(
        (v) => `- \`${v.name}\` *(${v.typeName})*: \`${v.preview.replace(/`/g, "'")}\``
      );
      stream.markdown(`**Live REPL Variables (${res.variables.length})**\n\n${lines.join("\n")}`);
      return {};
    }

    if (command === "clear") {
      const res = await host.clearConversation();
      stream.markdown(`Conversation reset. Preserved **${res.preservedVarCount}** live REPL variable${res.preservedVarCount === 1 ? "" : "s"}.`);
      onVariablesChanged();
      return {};
    }

    if (command === "trace") {
      openCallGraph();
      const summary = getGraphState().summary;
      stream.markdown(
        `Opened **JAZ Call Graph** (${summary.totalNodes} nodes · depth ${summary.maxDepth} · ${summary.totalSteps} steps · ${summary.totalPromptTokens + summary.totalCompletionTokens} tok).`
      );
      return {};
    }

    if (command === "backend") {
      const raw = request.prompt.trim();
      if (!raw) {
        const init = await host.ensureStarted();
        stream.markdown(`Active backend: **${init.backend}** · model: \`${init.model}\`\n\nSwitch with \`/backend vscode-lm\`, \`/backend copilot [model]\`, \`/backend foundry [model]\`, or \`/backend mock\`.`);
        return {};
      }
      const [backendArg, modelArg] = raw.split(/\s+/);
      const normalized = backendArg?.toLowerCase() as JazBackendKind;
      if (!["vscode-lm", "copilot", "foundry", "mock"].includes(normalized)) {
        stream.markdown(`Unknown backend \`${backendArg}\`. Use \`vscode-lm\`, \`copilot\`, \`foundry\`, or \`mock\`.`);
        return {};
      }
      const cfg = await host.configure({
        backend: normalized,
        model: modelArg
      });
      stream.markdown(`Switched JAZ backend to **${cfg.backend}** (model: \`${cfg.model}\`). Live REPL variables were preserved.`);
      return {};
    }

    if (command === "help") {
      stream.markdown(
        [
          "**JAZ Chat Commands**",
          "",
          "- `/eval <code>`: Run C# directly in the shared REPL state.",
          "- `/vars`: List live REPL variables and previews.",
          "- `/clear`: Reset the conversation thread and keep live REPL variables.",
          "- `/trace`: Open the JAZ Call Graph panel.",
          "- `/backend [name] [model]`: Show or switch the active backend (`vscode-lm`, `copilot`, `foundry`, or `mock`).",
          "- `/help`: Show this reference.",
          "",
          "**Notebook Cell Syntax (`.jaznb`)**",
          "",
          "- `csharp` cell: Run C# statements in the shared `CSharpReplState`.",
          "- `jaz-prompt` cell: Run an agent loop that generates and runs C# code.",
          "- `x: int <- prompt`: Capture a typed result into variable `x`.",
          "- `?expr`: Show the exact `ValueRenderer` output for an expression."
        ].join("\n")
      );
      return {};
    }

    const prompt = request.prompt.trim();
    if (!prompt) {
      stream.markdown("Ask `@jaz` to compute, analyze, or run recursive C# tasks. Use `/eval`, `/vars`, `/clear`, `/trace`, `/backend`, or `/help`.");
      return {};
    }

    stream.progress("Running JAZ agent loop...");
    const traceSub = host.onTraceEvent((evt: JazTraceEvent) => {
      if (evt.span === "llm_query" && evt.stage === "enter") {
        stream.progress(`Iteration ${(evt.iteration ?? 0) + 1} (depth ${evt.depth}): querying model...`);
      } else if (evt.span === "repl_exec" && evt.stage === "enter") {
        stream.progress(`Iteration ${(evt.iteration ?? 0) + 1} (depth ${evt.depth}): running C# REPL...`);
      } else if (evt.span === "llm_query" && evt.stage === "retry") {
        stream.progress(`Retrying model call (attempt #${evt.retryAttempt ?? 2})...`);
      }
    });

    try {
      const chatModel = host.backend === "vscode-lm" ? request.model : undefined;
      const result = await host.invokeAgent({ prompt }, token, chatModel);
      if (result.outcome === "completed") {
        stream.markdown(`${result.value ?? "null"}\n\n`);
        const totalTok = result.promptTokens + result.completionTokens;
        stream.markdown(
          `_${result.steps} step${result.steps === 1 ? "" : "s"} · ${result.durationMs.toFixed(0)} ms · ${totalTok} tok${result.costUsd > 0 ? ` · $${result.costUsd.toFixed(4)}` : ""}_`
        );
      } else {
        stream.markdown(`**JAZ ${result.outcome}:** ${result.error ?? "No details."}`);
      }
      stream.button({
        command: "jaz.openCallGraph",
        title: "Open Call Graph"
      });
      onVariablesChanged();
      return {};
    } finally {
      traceSub.dispose();
    }
  };

  const participant = vscode.chat.createChatParticipant("jaz.participant", handler);
  participant.iconPath = vscode.Uri.joinPath(extensionUri, "media", "jaz-icon.svg");
  return participant;
}
