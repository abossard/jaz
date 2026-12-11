import type {
  CallGraphNode,
  CallGraphState,
  CallGraphStep,
  JazOutcomeKind
} from "../protocol/types.js";

export function escapeHtml(text: string): string {
  return text
    .replace(/&/g, "&amp;")
    .replace(/</g, "&lt;")
    .replace(/>/g, "&gt;")
    .replace(/"/g, "&quot;");
}

export function formatDuration(ms: number): string {
  if (!Number.isFinite(ms) || ms <= 0) {
    return "0ms";
  }
  if (ms < 1000) {
    return `${Math.round(ms)}ms`;
  }
  return `${(ms / 1000).toFixed(2)}s`;
}

export function formatTokens(prompt: number, completion: number): string {
  const total = prompt + completion;
  if (total === 0) {
    return "0 tok";
  }
  if (total >= 1000) {
    return `${(total / 1000).toFixed(1)}k tok`;
  }
  return `${total} tok`;
}

export function formatCost(cost: number): string {
  if (!cost || cost <= 0) {
    return "$0.00";
  }
  if (cost < 0.01) {
    return `$${cost.toFixed(4)}`;
  }
  return `$${cost.toFixed(3)}`;
}

export function statusClass(status: JazOutcomeKind): string {
  switch (status) {
    case "running":
      return "is-running";
    case "failed":
    case "raised":
    case "aborted":
      return "is-error";
    case "cancelled":
      return "is-warn";
    default:
      return "is-ok";
  }
}

export function truncateText(text: string, maxChars: number): string {
  if (text.length <= maxChars) {
    return text;
  }
  return `${text.slice(0, Math.max(0, maxChars - 3))}...`;
}

export function isNodeError(node: CallGraphNode): boolean {
  return (
    node.errorCount > 0 ||
    node.status === "failed" ||
    node.status === "raised" ||
    node.status === "aborted" ||
    Boolean(node.exception)
  );
}

export function isStepError(step: CallGraphStep): boolean {
  return Boolean(
    step.llmException ||
      step.replException ||
      step.llmStatus === "failed" ||
      step.llmStatus === "raised" ||
      step.llmStatus === "aborted" ||
      step.replStatus === "failed" ||
      step.replStatus === "raised" ||
      step.replStatus === "aborted"
  );
}

export function shouldStepExpandByDefault(
  step: CallGraphStep,
  index: number,
  totalSteps: number
): boolean {
  return isStepError(step) || index === totalSteps - 1;
}

export function deduplicateStdoutAndError(
  stdout: string | undefined,
  error: string | undefined
): { readonly stdout?: string; readonly error?: string } {
  const cleanError = error && error.trim().length > 0 ? error : undefined;
  const cleanStdout = stdout && stdout.trim().length > 0 ? stdout : undefined;

  if (!cleanError || !cleanStdout) {
    return { stdout: cleanStdout, error: cleanError };
  }

  const normalizedStdout = cleanStdout.replace(/\r\n/g, "\n").trim();
  const normalizedError = cleanError.replace(/\r\n/g, "\n").trim();

  if (normalizedStdout === normalizedError) {
    return { stdout: undefined, error: cleanError };
  }

  if (normalizedStdout.endsWith(normalizedError)) {
    const remainder = normalizedStdout
      .slice(0, normalizedStdout.length - normalizedError.length)
      .trimEnd();
    return {
      stdout: remainder.length > 0 ? remainder : undefined,
      error: cleanError
    };
  }

  return { stdout: cleanStdout, error: cleanError };
}

export function buildBreadcrumb(
  state: CallGraphState,
  nodeId: string
): readonly CallGraphNode[] {
  const trail: CallGraphNode[] = [];
  const seen = new Set<string>();
  let cursor: string | undefined = nodeId;

  while (cursor && !seen.has(cursor)) {
    const node: CallGraphNode | undefined = state.nodes[cursor];
    if (!node) {
      break;
    }
    seen.add(cursor);
    trail.push(node);
    cursor = node.parentId;
  }

  trail.reverse();
  return trail;
}
