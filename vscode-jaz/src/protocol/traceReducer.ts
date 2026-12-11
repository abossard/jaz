import type {
  CallGraphEdge,
  CallGraphNode,
  CallGraphRetry,
  CallGraphState,
  CallGraphStep,
  JazOutcomeKind,
  JazTraceEvent,
  SessionSummary
} from "./types.js";

const EMPTY_SUMMARY: SessionSummary = {
  totalNodes: 0,
  rootCount: 0,
  maxDepth: 0,
  runningCount: 0,
  errorCount: 0,
  retryCount: 0,
  totalSteps: 0,
  totalPromptTokens: 0,
  totalCompletionTokens: 0,
  totalCachedTokens: 0,
  totalCostUsd: 0,
  totalDurationMs: 0,
  sourceLabel: "Live Session"
};

export function createEmptyCallGraphState(
  sourceLabel = "Live Session",
  sessionId?: string
): CallGraphState {
  return {
    sessionId,
    nodes: {},
    rootIds: [],
    edges: [],
    summary: { ...EMPTY_SUMMARY, sourceLabel },
    selectedNodeId: undefined,
    lastSeq: 0
  };
}

export function reduceTraceEvents(
  initial: CallGraphState,
  events: readonly JazTraceEvent[],
  sourceLabel?: string
): CallGraphState {
  // Mutable working copy scoped to one pure fold pass so 100+ nodes reduce in <5ms.
  const nodes: Record<string, MutableNode> = {};
  for (const [id, node] of Object.entries(initial.nodes)) {
    nodes[id] = cloneToMutable(node);
  }

  let nextOrder = Object.keys(nodes).length;
  let lastSeq = initial.lastSeq;
  let sessionId = initial.sessionId;

  for (const event of events) {
    lastSeq = Math.max(lastSeq, event.seq);
    sessionId ??= event.sessionId;
    nextOrder = applyEventInPlace(nodes, event, nextOrder);
  }

  return finalizeGraph(
    nodes,
    sourceLabel ?? initial.summary.sourceLabel,
    initial.selectedNodeId,
    lastSeq,
    sessionId
  );
}

export function reduceTraceEvent(
  state: CallGraphState,
  event: JazTraceEvent
): CallGraphState {
  return reduceTraceEvents(state, [event]);
}

interface MutableStep {
  iteration: number;
  model?: string;
  llmStatus: JazOutcomeKind;
  llmDurationMs: number;
  promptTokens: number;
  completionTokens: number;
  cachedTokens: number;
  costUsd: number;
  messages: CallGraphStep["messages"];
  responseText?: string;
  llmException?: string;
  retries: CallGraphRetry[];
  replStatus: JazOutcomeKind;
  replDurationMs: number;
  code?: string;
  stdout?: string;
  replReturnValue?: string;
  replException?: string;
  tokensCounted: boolean;
}

interface MutableNode {
  id: string;
  invokeId: string;
  kind: "invoke" | "repl_user";
  requestId: string;
  parentId?: string;
  parentInvokeId?: string;
  parentReplIteration?: number;
  depth: number;
  status: JazOutcomeKind;
  label: string;
  prompt?: string;
  model?: string;
  target?: string;
  returnType?: string;
  returnValue?: string;
  exception?: string;
  code?: string;
  stdout?: string;
  startedAt: string;
  endedAt?: string;
  durationMs: number;
  promptTokens: number;
  completionTokens: number;
  cachedTokens: number;
  costUsd: number;
  retryCount: number;
  errorCount: number;
  stepsByIteration: Map<number, MutableStep>;
  order: number;
}

function cloneToMutable(node: CallGraphNode): MutableNode {
  const stepsByIteration = new Map<number, MutableStep>();
  for (const step of node.steps) {
    stepsByIteration.set(step.iteration, {
      ...step,
      retries: [...step.retries],
      tokensCounted: step.promptTokens > 0 || step.completionTokens > 0 || step.cachedTokens > 0 || step.costUsd > 0
    });
  }
  return {
    id: node.id,
    invokeId: node.invokeId ?? node.id,
    kind: node.kind,
    requestId: node.requestId,
    parentId: node.parentId,
    parentInvokeId: node.parentInvokeId ?? node.parentId,
    parentReplIteration: node.parentReplIteration,
    depth: node.depth,
    status: node.status,
    label: node.label,
    prompt: node.prompt,
    model: node.model,
    target: node.target,
    returnType: node.returnType,
    returnValue: node.returnValue,
    exception: node.exception,
    code: node.code,
    stdout: node.stdout,
    startedAt: node.startedAt,
    endedAt: node.endedAt,
    durationMs: node.durationMs,
    promptTokens: node.promptTokens,
    completionTokens: node.completionTokens,
    cachedTokens: node.cachedTokens,
    costUsd: node.costUsd,
    retryCount: node.retryCount,
    errorCount: node.errorCount,
    stepsByIteration,
    order: node.order
  };
}

function ensureNode(
  nodes: Record<string, MutableNode>,
  event: JazTraceEvent,
  nextOrder: number
): { node: MutableNode; nextOrder: number } {
  const existing = nodes[event.invokeId];
  if (existing) {
    if (!existing.parentId && event.parentInvokeId && event.parentInvokeId !== event.invokeId) {
      existing.parentId = event.parentInvokeId;
      existing.parentInvokeId = event.parentInvokeId;
    }
    if (existing.parentReplIteration === undefined && event.parentReplIteration !== undefined) {
      existing.parentReplIteration = event.parentReplIteration;
    }
    if (!existing.model && event.model) {
      existing.model = event.model;
    }
    if (event.depth > 0 && existing.depth <= 0) {
      existing.depth = event.depth;
    }
    return { node: existing, nextOrder };
  }

  const kind: "invoke" | "repl_user" = event.span === "repl_user" ? "repl_user" : "invoke";
  const created: MutableNode = {
    id: event.invokeId,
    invokeId: event.invokeId,
    kind,
    requestId: event.requestId,
    parentId: event.parentInvokeId && event.parentInvokeId !== event.invokeId ? event.parentInvokeId : undefined,
    parentInvokeId: event.parentInvokeId && event.parentInvokeId !== event.invokeId ? event.parentInvokeId : undefined,
    parentReplIteration: event.parentReplIteration,
    depth: Math.max(1, event.depth || 1),
    status: event.stage === "exit" ? normalizeOutcome(event.outcome, event.exception) : "running",
    label: deriveLabel(kind, event.prompt, event.code, event.target, event.invokeId),
    prompt: event.prompt,
    model: event.model,
    target: event.target,
    returnType: event.returnType,
    code: event.span === "repl_user" ? event.code : undefined,
    stdout: event.span === "repl_user" ? event.stdout : undefined,
    startedAt: event.timestampUtc,
    durationMs: 0,
    promptTokens: 0,
    completionTokens: 0,
    cachedTokens: 0,
    costUsd: 0,
    retryCount: 0,
    errorCount: 0,
    stepsByIteration: new Map(),
    order: nextOrder
  };
  nodes[event.invokeId] = created;
  return { node: created, nextOrder: nextOrder + 1 };
}

function ensureStep(node: MutableNode, iteration: number, model?: string): MutableStep {
  const existing = node.stepsByIteration.get(iteration);
  if (existing) {
    if (!existing.model && model) {
      existing.model = model;
    }
    return existing;
  }

  const created: MutableStep = {
    iteration,
    model: model ?? node.model,
    llmStatus: "running",
    llmDurationMs: 0,
    promptTokens: 0,
    completionTokens: 0,
    cachedTokens: 0,
    costUsd: 0,
    messages: [],
    retries: [],
    replStatus: "running",
    replDurationMs: 0,
    tokensCounted: false
  };
  node.stepsByIteration.set(iteration, created);
  return created;
}

function applyEventInPlace(
  nodes: Record<string, MutableNode>,
  event: JazTraceEvent,
  nextOrder: number
): number {
  const result = ensureNode(nodes, event, nextOrder);
  const node = result.node;
  const updatedOrder = result.nextOrder;

  if (event.span === "repl_user") {
    node.kind = "repl_user";
    if (event.code !== undefined) {
      node.code = event.code;
    }
    if (event.stdout !== undefined) {
      node.stdout = event.stdout;
    }
    if (event.returnValue !== undefined) {
      node.returnValue = event.returnValue;
    }
    if (event.exception !== undefined) {
      node.exception = event.exception;
      node.errorCount += 1;
    }
    node.durationMs = Math.max(node.durationMs, event.elapsedMs || 0);
    node.endedAt = event.timestampUtc;
    node.status = normalizeOutcome(event.outcome, event.exception);
    node.label = deriveLabel("repl_user", undefined, node.code, undefined, node.id);
    return updatedOrder;
  }

  if (event.span === "invoke") {
    if (event.prompt !== undefined && event.prompt.length > 0) {
      node.prompt = event.prompt;
    }
    if (event.target !== undefined) {
      node.target = event.target;
    }
    if (event.returnType !== undefined) {
      node.returnType = event.returnType;
    }
    if (event.model !== undefined) {
      node.model = event.model;
    }
    node.label = deriveLabel("invoke", node.prompt, undefined, node.target, node.id);

    if (event.stage === "enter") {
      node.startedAt = event.timestampUtc;
      node.status = "running";
    } else if (event.stage === "complete" || event.stage === "exit") {
      if (event.returnValue !== undefined) {
        node.returnValue = event.returnValue;
      }
      if (event.exception !== undefined) {
        node.exception = event.exception;
      }
      if (event.stage === "exit") {
        node.endedAt = event.timestampUtc;
        node.durationMs = Math.max(node.durationMs, event.elapsedMs || 0);
        node.status = normalizeOutcome(event.outcome, event.exception);
        if (isErrorOutcome(node.status) && node.errorCount === 0) {
          node.errorCount += 1;
        }
        // If loaded from ATIF with aggregated final metrics and no per-step totals, apply them.
        if (node.promptTokens === 0 && event.promptTokens) {
          node.promptTokens = event.promptTokens;
        }
        if (node.completionTokens === 0 && event.completionTokens) {
          node.completionTokens = event.completionTokens;
        }
        if (node.cachedTokens === 0 && event.cachedTokens) {
          node.cachedTokens = event.cachedTokens;
        }
        if (node.costUsd === 0 && event.costUsd) {
          node.costUsd = event.costUsd;
        }
      }
    }
    return updatedOrder;
  }

  const iteration = event.iteration ?? 0;
  const step = ensureStep(node, iteration, event.model);

  if (event.span === "llm_query") {
    if (event.messages && event.messages.length > 0) {
      step.messages = event.messages;
    }
    if (event.responseText !== undefined) {
      step.responseText = event.responseText;
    }
    if (event.stage === "retry") {
      step.retries.push({
        attempt: event.retryAttempt ?? step.retries.length + 2,
        delayMs: event.retryDelayMs ?? 0,
        failureKind: event.failureKind ?? "Unknown",
        exception: event.exception,
        timestampUtc: event.timestampUtc
      });
      node.retryCount += 1;
    } else if (event.stage === "complete" || event.stage === "exit") {
      step.llmDurationMs = Math.max(step.llmDurationMs, event.elapsedMs || 0);
      if (event.stage === "exit") {
        step.llmStatus = normalizeOutcome(event.outcome, event.exception);
        if (event.exception) {
          step.llmException = event.exception;
          node.errorCount += 1;
        }
        if (!step.tokensCounted) {
          step.promptTokens = event.promptTokens ?? 0;
          step.completionTokens = event.completionTokens ?? 0;
          step.cachedTokens = event.cachedTokens ?? 0;
          step.costUsd = event.costUsd ?? 0;
          step.tokensCounted = true;
          node.promptTokens += step.promptTokens;
          node.completionTokens += step.completionTokens;
          node.cachedTokens += step.cachedTokens;
          node.costUsd += step.costUsd;
        }
      }
    }
    return updatedOrder;
  }

  if (event.span === "repl_exec") {
    if (event.code !== undefined) {
      step.code = event.code;
    }
    if (event.stdout !== undefined) {
      step.stdout = event.stdout;
    }
    if (event.returnValue !== undefined) {
      step.replReturnValue = event.returnValue;
    }
    if (event.exception !== undefined) {
      step.replException = event.exception;
    }
    if (event.stage === "complete" || event.stage === "exit") {
      step.replDurationMs = Math.max(step.replDurationMs, event.elapsedMs || 0);
      if (event.stage === "exit") {
        step.replStatus = normalizeOutcome(event.outcome, event.exception);
        if (event.exception) {
          node.errorCount += 1;
        }
      }
    }
  }

  return updatedOrder;
}

function finalizeGraph(
  mutableNodes: Record<string, MutableNode>,
  sourceLabel: string,
  previousSelectedId: string | undefined,
  lastSeq: number,
  sessionId: string | undefined
): CallGraphState {
  const ordered = Object.values(mutableNodes).sort((a, b) => a.order - b.order);
  const childrenMap = new Map<string, string[]>();
  const rootIds: string[] = [];

  for (const node of ordered) {
    childrenMap.set(node.id, []);
  }

  // Guard against parent cycles before building adjacency lists.
  const sanitizedParent = new Map<string, string | undefined>();
  for (const node of ordered) {
    const parent = sanitizeParentId(node.id, node.parentId, mutableNodes);
    sanitizedParent.set(node.id, parent);
    if (parent && childrenMap.has(parent)) {
      childrenMap.get(parent)!.push(node.id);
    } else {
      rootIds.push(node.id);
    }
  }

  // Compute canonical depths from tree topology while preserving recorded depth if deeper.
  const computedDepth = new Map<string, number>();
  const visitDepth = (id: string, depth: number): void => {
    if (computedDepth.has(id)) {
      return;
    }
    computedDepth.set(id, depth);
    for (const childId of childrenMap.get(id) ?? []) {
      visitDepth(childId, depth + 1);
    }
  };
  for (const rootId of rootIds) {
    visitDepth(rootId, 1);
  }

  const edges: CallGraphEdge[] = [];
  for (const parent of ordered) {
    const kids = childrenMap.get(parent.id) ?? [];
    // Group children by parentReplIteration to identify parallel gather siblings.
    const countsByIter = new Map<string, number>();
    for (const childId of kids) {
      const iterKey = String(mutableNodes[childId]?.parentReplIteration ?? "none");
      countsByIter.set(iterKey, (countsByIter.get(iterKey) ?? 0) + 1);
    }
    for (const childId of kids) {
      const child = mutableNodes[childId]!;
      const iterKey = String(child.parentReplIteration ?? "none");
      edges.push({
        id: `${parent.id}->${childId}`,
        fromId: parent.id,
        toId: childId,
        iteration: child.parentReplIteration,
        parallelGroupSize: countsByIter.get(iterKey) ?? 1
      });
    }
  }

  const immutableNodes: Record<string, CallGraphNode> = {};
  let maxDepth = 0;
  let runningCount = 0;
  let errorCount = 0;
  let retryCount = 0;
  let totalSteps = 0;
  let totalPromptTokens = 0;
  let totalCompletionTokens = 0;
  let totalCachedTokens = 0;
  let totalCostUsd = 0;
  let totalDurationMs = 0;

  for (const m of ordered) {
    const depth = computedDepth.get(m.id) ?? m.depth;
    const steps: CallGraphStep[] = Array.from(m.stepsByIteration.values())
      .sort((a, b) => a.iteration - b.iteration)
      .map((s) => ({
        iteration: s.iteration,
        model: s.model,
        llmStatus: s.llmStatus,
        llmDurationMs: s.llmDurationMs,
        promptTokens: s.promptTokens,
        completionTokens: s.completionTokens,
        cachedTokens: s.cachedTokens,
        costUsd: s.costUsd,
        messages: s.messages,
        responseText: s.responseText,
        llmException: s.llmException,
        retries: s.retries,
        replStatus: s.replStatus,
        replDurationMs: s.replDurationMs,
        code: s.code,
        stdout: s.stdout,
        replReturnValue: s.replReturnValue,
        replException: s.replException
      }));

    const node: CallGraphNode = {
      id: m.id,
      invokeId: m.invokeId,
      kind: m.kind,
      requestId: m.requestId,
      parentId: sanitizedParent.get(m.id),
      parentInvokeId: sanitizedParent.get(m.id) ?? m.parentInvokeId,
      parentReplIteration: m.parentReplIteration,
      childIds: childrenMap.get(m.id) ?? [],
      depth,
      status: m.status,
      label: m.label,
      prompt: m.prompt,
      model: m.model,
      target: m.target,
      returnType: m.returnType,
      returnValue: m.returnValue,
      exception: m.exception,
      code: m.code,
      stdout: m.stdout,
      startedAt: m.startedAt,
      endedAt: m.endedAt,
      durationMs: m.durationMs,
      promptTokens: m.promptTokens,
      completionTokens: m.completionTokens,
      cachedTokens: m.cachedTokens,
      costUsd: m.costUsd,
      retryCount: m.retryCount,
      errorCount: m.errorCount,
      steps,
      order: m.order
    };

    immutableNodes[m.id] = node;
    maxDepth = Math.max(maxDepth, depth);
    if (node.status === "running") {
      runningCount += 1;
    }
    errorCount += node.errorCount;
    retryCount += node.retryCount;
    totalSteps += steps.length;
    totalPromptTokens += node.promptTokens;
    totalCompletionTokens += node.completionTokens;
    totalCachedTokens += node.cachedTokens;
    totalCostUsd += node.costUsd;
    if (!node.parentId) {
      totalDurationMs += node.durationMs;
    }
  }

  const selectedNodeId =
    previousSelectedId && immutableNodes[previousSelectedId]
      ? previousSelectedId
      : rootIds[0];

  return {
    sessionId,
    nodes: immutableNodes,
    rootIds,
    edges,
    summary: {
      totalNodes: ordered.length,
      rootCount: rootIds.length,
      maxDepth,
      runningCount,
      errorCount,
      retryCount,
      totalSteps,
      totalPromptTokens,
      totalCompletionTokens,
      totalCachedTokens,
      totalCostUsd,
      totalDurationMs,
      sourceLabel
    },
    selectedNodeId,
    lastSeq
  };
}

function sanitizeParentId(
  nodeId: string,
  parentId: string | undefined,
  nodes: Record<string, MutableNode>
): string | undefined {
  if (!parentId || parentId === nodeId || !nodes[parentId]) {
    return undefined;
  }

  const seen = new Set<string>([nodeId]);
  let cursor: string | undefined = parentId;
  while (cursor) {
    if (seen.has(cursor)) {
      return undefined;
    }
    seen.add(cursor);
    cursor = nodes[cursor]?.parentId;
  }
  return parentId;
}

function normalizeOutcome(outcome: string | undefined, exception: string | undefined): JazOutcomeKind {
  switch (outcome?.toLowerCase()) {
    case "completed":
      return "completed";
    case "raised":
      return "raised";
    case "aborted":
      return "aborted";
    case "cancelled":
      return "cancelled";
    case "failed":
      return "failed";
    case "retry":
      return "retry";
    default:
      return exception ? "failed" : "completed";
  }
}

function isErrorOutcome(status: JazOutcomeKind): boolean {
  return status === "failed" || status === "raised" || status === "aborted";
}

function deriveLabel(
  kind: "invoke" | "repl_user",
  prompt: string | undefined,
  code: string | undefined,
  target: string | undefined,
  id: string
): string {
  const raw =
    kind === "repl_user"
      ? (code ?? "").trim().split(/\r?\n/)[0] ?? "C# Eval"
      : (prompt ?? "").trim().split(/\r?\n/)[0] ?? "";
  const compact = raw.replace(/\s+/g, " ").trim();
  const prefix = target ? `${target} <- ` : "";
  if (compact.length > 0) {
    const combined = `${prefix}${compact}`;
    return combined.length > 48 ? `${combined.slice(0, 45)}...` : combined;
  }
  return kind === "repl_user" ? `C# ${id.slice(-6)}` : `Invoke ${id.slice(0, 8)}`;
}
