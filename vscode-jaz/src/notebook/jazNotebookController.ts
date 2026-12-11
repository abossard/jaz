import * as vscode from "vscode";
import type { JazHostClient } from "../host/jazHostClient.js";
import type { JazTraceEvent } from "../protocol/types.js";

export type ParsedCellDirective =
  | { readonly kind: "inspect"; readonly expression: string }
  | { readonly kind: "agent"; readonly prompt: string; readonly target?: string; readonly returnType?: string };

const IDENTIFIER_RE = /^[A-Za-z_][A-Za-z0-9_]*$/;
const TYPE_NAME_RE = /^[A-Za-z0-9_<>?,\s]+$/;

export function parseNotebookPromptDirective(source: string): ParsedCellDirective {
  const trimmed = source.trim();
  if (trimmed.startsWith("?")) {
    return { kind: "inspect", expression: trimmed.slice(1).trim() };
  }

  const normalized = trimmed.startsWith("%") ? trimmed.slice(1).trimStart() : trimmed;
  const arrowIndex = normalized.indexOf("<-");
  if (arrowIndex > 0) {
    const left = normalized.slice(0, arrowIndex).trim();
    const prompt = normalized.slice(arrowIndex + 2).trim();
    if (left.length > 0 && prompt.length > 0) {
      const colonIndex = left.indexOf(":");
      if (colonIndex > 0) {
        const target = left.slice(0, colonIndex).trim();
        const returnType = left.slice(colonIndex + 1).trim().toLowerCase();
        if (IDENTIFIER_RE.test(target) && TYPE_NAME_RE.test(returnType)) {
          return { kind: "agent", prompt, target, returnType };
        }
      }

      const parts = left.split(/\s+/).filter(Boolean);
      if (parts.length === 2 && IDENTIFIER_RE.test(parts[1]!) && TYPE_NAME_RE.test(parts[0]!)) {
        return {
          kind: "agent",
          prompt,
          target: parts[1]!,
          returnType: parts[0]!.toLowerCase()
        };
      }

      if (IDENTIFIER_RE.test(left)) {
        return { kind: "agent", prompt, target: left };
      }
    }
  }

  return { kind: "agent", prompt: normalized };
}

export class JazNotebookController implements vscode.Disposable {
  public static readonly CONTROLLER_ID = "jaz-repl-controller";
  public static readonly NOTEBOOK_TYPE = "jaz-repl";

  private readonly controller: vscode.NotebookController;
  private executionOrder = 0;

  constructor(
    private readonly host: JazHostClient,
    private readonly onVariablesChanged: () => void
  ) {
    this.controller = vscode.notebooks.createNotebookController(
      JazNotebookController.CONTROLLER_ID,
      JazNotebookController.NOTEBOOK_TYPE,
      "JAZ (.NET 11 C# REPL)"
    );
    this.controller.supportedLanguages = ["csharp", "jaz-prompt", "markdown"];
    this.controller.supportsExecutionOrder = true;
    this.controller.description = "Shared CSharpReplState + JAZ Agent Loop";
    this.controller.executeHandler = (cells) => this.executeCells(cells);
  }

  public updateDescription(backend: string, model: string): void {
    this.controller.description = `${backend} · ${model}`;
  }

  public async openNewReplNotebook(viewColumn?: vscode.ViewColumn): Promise<vscode.NotebookEditor> {
    const data = new vscode.NotebookData([
      new vscode.NotebookCellData(
        vscode.NotebookCellKind.Code,
        'var items = new List<int> { 10, 20, 12 };\nConsole.WriteLine($"Count = {items.Count}");\nreturn items.Sum();',
        "csharp"
      ),
      new vscode.NotebookCellData(
        vscode.NotebookCellKind.Code,
        "doubled: int <- Multiply the sum of items by 2 and return it as an integer.",
        "jaz-prompt"
      )
    ]);
    const document = await vscode.workspace.openNotebookDocument(
      JazNotebookController.NOTEBOOK_TYPE,
      data
    );
    return vscode.window.showNotebookDocument(
      document,
      viewColumn ? { viewColumn } : undefined
    );
  }

  public dispose(): void {
    this.controller.dispose();
  }

  private async executeCells(cells: vscode.NotebookCell[]): Promise<void> {
    for (const cell of cells) {
      await this.executeCell(cell);
    }
  }

  private async executeCell(cell: vscode.NotebookCell): Promise<void> {
    const execution = this.controller.createNotebookCellExecution(cell);
    execution.executionOrder = ++this.executionOrder;
    execution.start(Date.now());
    await execution.clearOutput();

    const source = cell.document.getText().trim();
    if (source.length === 0) {
      execution.end(true, Date.now());
      return;
    }

    try {
      if (cell.document.languageId === "csharp") {
        await this.executeCSharpCell(execution, source);
      } else {
        await this.executeAgentCell(execution, source);
      }
      this.onVariablesChanged();
    } catch (error) {
      const message = error instanceof Error ? error.message : String(error);
      await execution.appendOutput(
        new vscode.NotebookCellOutput([
          vscode.NotebookCellOutputItem.error(new Error(message))
        ])
      );
      execution.end(false, Date.now());
    }
  }

  private async executeCSharpCell(
    execution: vscode.NotebookCellExecution,
    code: string
  ): Promise<void> {
    const result = await this.host.executeCSharp({ code }, execution.token);
    const items: vscode.NotebookCellOutputItem[] = [];

    if (result.stdout.length > 0) {
      items.push(vscode.NotebookCellOutputItem.stdout(result.stdout));
    }
    if (result.error) {
      items.push(vscode.NotebookCellOutputItem.error(new Error(result.error)));
    } else if (result.value !== undefined) {
      const label = result.typeName ? `${result.value}  (${result.typeName})` : result.value;
      items.push(vscode.NotebookCellOutputItem.text(label, "text/plain"));
    }

    if (items.length > 0) {
      await execution.replaceOutput([new vscode.NotebookCellOutput(items)]);
    }
    execution.end(result.succeeded, Date.now());
  }

  private async executeAgentCell(
    execution: vscode.NotebookCellExecution,
    source: string
  ): Promise<void> {
    const directive = parseNotebookPromptDirective(source);
    if (directive.kind === "inspect") {
      if (directive.expression.length === 0) {
        execution.end(true, Date.now());
        return;
      }
      const inspected = await this.host.inspectVar(directive.expression);
      const md = `**${inspected.name}** \`(${inspected.typeName})\`\n\n\`\`\`text\n${inspected.value}\n\`\`\``;
      await execution.replaceOutput([
        new vscode.NotebookCellOutput([vscode.NotebookCellOutputItem.text(md, "text/markdown")])
      ]);
      execution.end(true, Date.now());
      return;
    }

    const liveLines: string[] = [];
    const renderProgress = (): Promise<void> => {
      const md = liveLines.join("\n");
      return Promise.resolve(
        execution.replaceOutput([
          new vscode.NotebookCellOutput([vscode.NotebookCellOutputItem.text(md, "text/markdown")])
        ])
      );
    };

    const traceSub = this.host.onTraceEvent((evt: JazTraceEvent) => {
      const line = formatLiveStepLine(evt);
      if (line) {
        liveLines.push(line);
        void renderProgress();
      }
    });

    try {
      const result = await this.host.invokeAgent(
        {
          prompt: directive.prompt,
          target: directive.target,
          returnType: directive.returnType
        },
        execution.token
      );

      const outputs: vscode.NotebookCellOutput[] = [];
      if (liveLines.length > 0) {
        outputs.push(
          new vscode.NotebookCellOutput([
            vscode.NotebookCellOutputItem.text(
              `<details><summary>Trace (${result.steps} steps · ${result.durationMs.toFixed(0)} ms)</summary>\n\n${liveLines.join("\n")}\n</details>`,
              "text/markdown"
            )
          ])
        );
      }

      if (result.outcome === "completed") {
        const summary = result.target
          ? `\`${result.target}\` (${result.typeName ?? "object"}) = \`${result.value ?? "null"}\``
          : `**=>** ${result.value ?? "null"}`;
        const metrics = `${result.steps} step${result.steps === 1 ? "" : "s"} · ${result.durationMs.toFixed(0)} ms · ${result.promptTokens + result.completionTokens} tok${result.costUsd > 0 ? ` · $${result.costUsd.toFixed(4)}` : ""}`;
        outputs.push(
          new vscode.NotebookCellOutput([
            vscode.NotebookCellOutputItem.text(`${summary}\n\n_${metrics}_`, "text/markdown")
          ])
        );
        await execution.replaceOutput(outputs);
        execution.end(true, Date.now());
      } else {
        outputs.push(
          new vscode.NotebookCellOutput([
            vscode.NotebookCellOutputItem.error(new Error(result.error ?? `Invocation ${result.outcome}.`))
          ])
        );
        await execution.replaceOutput(outputs);
        execution.end(false, Date.now());
      }
    } finally {
      traceSub.dispose();
    }
  }
}

function formatLiveStepLine(evt: JazTraceEvent): string | undefined {
  const indent = "  ".repeat(Math.max(0, evt.depth - 1));
  if (evt.span === "invoke" && evt.stage === "enter" && evt.parentInvokeId) {
    return `${indent}- Sub-invoke \`${evt.invokeId.slice(0, 8)}\` (depth ${evt.depth})`;
  }
  if (evt.span === "llm_query" && evt.stage === "retry") {
    return `${indent}- Retry #${evt.retryAttempt ?? 2} (${evt.failureKind ?? "error"}) after ${evt.retryDelayMs ?? 0} ms`;
  }
  if (evt.span === "repl_exec" && evt.stage === "exit") {
    const stepNum = (evt.iteration ?? 0) + 1;
    const status = evt.exception ? `error: ${evt.exception}` : `${evt.elapsedMs.toFixed(0)} ms`;
    return `${indent}- Step ${stepNum} REPL (${status})`;
  }
  return undefined;
}
