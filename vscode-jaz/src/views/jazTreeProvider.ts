import * as vscode from "vscode";
import type {
  CallGraphNode,
  CallGraphState,
  CallGraphStep,
  JazOutcomeKind,
  VariableSummary
} from "../protocol/types.js";

export type CallHierarchyItem =
  | { readonly kind: "node"; readonly node: CallGraphNode }
  | { readonly kind: "step"; readonly nodeId: string; readonly step: CallGraphStep };

export class CallHierarchyTreeProvider
  implements vscode.TreeDataProvider<CallHierarchyItem>, vscode.Disposable
{
  private readonly emitter = new vscode.EventEmitter<CallHierarchyItem | undefined | void>();
  public readonly onDidChangeTreeData = this.emitter.event;

  constructor(private readonly getState: () => CallGraphState) {}

  public refresh(): void {
    this.emitter.fire();
  }

  public findNodeItem(nodeId: string): CallHierarchyItem | undefined {
    const node = this.getState().nodes[nodeId];
    return node ? { kind: "node", node } : undefined;
  }

  public getParent(element: CallHierarchyItem): CallHierarchyItem | undefined {
    const state = this.getState();
    const nodeId = element.kind === "node" ? element.node.id : element.nodeId;
    if (element.kind === "step") {
      const node = state.nodes[nodeId];
      return node ? { kind: "node", node } : undefined;
    }
    const parentId = element.node.parentId;
    const parent = parentId ? state.nodes[parentId] : undefined;
    return parent ? { kind: "node", node: parent } : undefined;
  }

  public getTreeItem(element: CallHierarchyItem): vscode.TreeItem {
    if (element.kind === "node") {
      const node = element.node;
      const hasChildren = node.childIds.length > 0 || node.steps.length > 0;
      const item = new vscode.TreeItem(
        node.label,
        hasChildren
          ? vscode.TreeItemCollapsibleState.Collapsed
          : vscode.TreeItemCollapsibleState.None
      );
      item.id = `node:${node.id}`;
      item.contextValue = "jazCallNode";
      const tokens = node.promptTokens + node.completionTokens;
      const parts: string[] = [`${node.durationMs.toFixed(0)}ms`];
      if (tokens > 0) {
        parts.push(`${tokens}tok`);
      }
      if (node.costUsd > 0) {
        parts.push(`$${node.costUsd.toFixed(4)}`);
      }
      if (node.retryCount > 0) {
        parts.push(`${node.retryCount}r`);
      }
      item.description = parts.join(" · ");
      item.iconPath = statusIcon(node.status, node.kind);
      item.tooltip = buildNodeTooltip(node);
      item.command = {
        command: "jaz.inspectCallNode",
        title: "Inspect Call",
        arguments: [node.id]
      };
      return item;
    }

    const { step, nodeId } = element;
    const label = `Step ${step.iteration + 1}${step.retries.length > 0 ? ` (${step.retries.length} retry)` : ""}`;
    const item = new vscode.TreeItem(label, vscode.TreeItemCollapsibleState.None);
    item.id = `step:${nodeId}:${step.iteration}`;
    item.contextValue = "jazCallStep";
    const totalMs = step.llmDurationMs + step.replDurationMs;
    const tok = step.promptTokens + step.completionTokens;
    item.description = `${totalMs.toFixed(0)}ms${tok > 0 ? ` · ${tok}tok` : ""}`;
    const stepStatus: JazOutcomeKind =
      step.llmException || step.replException
        ? "failed"
        : step.llmStatus === "running" || step.replStatus === "running"
          ? "running"
          : "completed";
    item.iconPath = statusIcon(stepStatus, "step");
    item.tooltip = new vscode.MarkdownString(
      `LLM: ${step.llmStatus} (${step.llmDurationMs.toFixed(0)} ms)\n\nREPL: ${step.replStatus} (${step.replDurationMs.toFixed(0)} ms)${step.replException ? `\n\nError: ${step.replException}` : ""}`
    );
    item.command = {
      command: "jaz.inspectCallNode",
      title: "Inspect Call",
      arguments: [nodeId]
    };
    return item;
  }

  public getChildren(element?: CallHierarchyItem): CallHierarchyItem[] {
    const state = this.getState();
    if (!element) {
      return state.rootIds
        .map((id) => state.nodes[id])
        .filter((node): node is CallGraphNode => node !== undefined)
        .map((node) => ({ kind: "node", node }));
    }

    if (element.kind === "node") {
      const children: CallHierarchyItem[] = [];
      for (const childId of element.node.childIds) {
        const child = state.nodes[childId];
        if (child) {
          children.push({ kind: "node", node: child });
        }
      }
      for (const step of element.node.steps) {
        children.push({ kind: "step", nodeId: element.node.id, step });
      }
      return children;
    }

    return [];
  }

  public dispose(): void {
    this.emitter.dispose();
  }
}

export class ReplVariablesTreeProvider
  implements vscode.TreeDataProvider<VariableSummary>, vscode.Disposable
{
  private readonly emitter = new vscode.EventEmitter<VariableSummary | undefined | void>();
  public readonly onDidChangeTreeData = this.emitter.event;

  private variables: readonly VariableSummary[] = [];

  public update(variables: readonly VariableSummary[]): void {
    this.variables = variables;
    this.emitter.fire();
  }

  public getTreeItem(element: VariableSummary): vscode.TreeItem {
    const item = new vscode.TreeItem(element.name, vscode.TreeItemCollapsibleState.None);
    item.contextValue = "jazVariable";
    item.description = `${element.typeName} = ${element.preview}`;
    item.iconPath = new vscode.ThemeIcon("symbol-variable");
    item.tooltip = new vscode.MarkdownString(
      `**${element.name}** \`(${element.typeName})\`\n\n\`\`\`text\n${element.preview}\n\`\`\``
    );
    item.command = {
      command: "jaz.inspectVar",
      title: "Inspect Variable",
      arguments: [element.name]
    };
    return item;
  }

  public getChildren(element?: VariableSummary): VariableSummary[] {
    if (element) {
      return [];
    }
    return [...this.variables];
  }

  public dispose(): void {
    this.emitter.dispose();
  }
}

function statusIcon(status: JazOutcomeKind, kind: "invoke" | "repl_user" | "step"): vscode.ThemeIcon {
  if (status === "running") {
    return new vscode.ThemeIcon("sync~spin", new vscode.ThemeColor("charts.blue"));
  }
  if (status === "failed" || status === "raised" || status === "aborted") {
    return new vscode.ThemeIcon("error", new vscode.ThemeColor("charts.red"));
  }
  if (status === "cancelled") {
    return new vscode.ThemeIcon("circle-slash", new vscode.ThemeColor("charts.yellow"));
  }
  if (kind === "repl_user") {
    return new vscode.ThemeIcon("code", new vscode.ThemeColor("charts.green"));
  }
  if (kind === "step") {
    return new vscode.ThemeIcon("debug-step-over", new vscode.ThemeColor("charts.green"));
  }
  return new vscode.ThemeIcon("pass", new vscode.ThemeColor("charts.green"));
}

function buildNodeTooltip(node: CallGraphNode): vscode.MarkdownString {
  const md = new vscode.MarkdownString();
  md.appendMarkdown(`**${node.label}**\n\n`);
  md.appendMarkdown(`- Status: \`${node.status}\`\n`);
  md.appendMarkdown(`- Depth: ${node.depth} · Steps: ${node.steps.length} · Duration: ${node.durationMs.toFixed(1)} ms\n`);
  if (node.model) {
    md.appendMarkdown(`- Model: \`${node.model}\`\n`);
  }
  if (node.returnValue !== undefined) {
    md.appendMarkdown(`- Return: \`${node.returnValue.slice(0, 200)}\`\n`);
  }
  if (node.exception) {
    md.appendMarkdown(`- Exception: \`${node.exception.slice(0, 200)}\`\n`);
  }
  return md;
}
