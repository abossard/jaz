import type {
  CallGraphState,
  JazOutcomeKind,
  JazTraceEvent,
  TraceMessage
} from "./types.js";

export type TraceScope = "selected" | "all";

export interface WireRetry {
  readonly attempt: number;
  readonly delayMs: number;
  readonly failureKind: string;
  readonly exception?: string;
}

export interface WireTurn {
  readonly invokeId: string;
  readonly requestId: string;
  readonly parentInvokeId?: string;
  readonly step: number;
  readonly iteration: number;
  readonly model?: string;
  readonly promptTokens: number;
  readonly completionTokens: number;
  readonly elapsedMs: number;
  readonly status: JazOutcomeKind | string;
  readonly messages: readonly TraceMessage[];
  readonly responseText?: string;
  readonly retries: readonly WireRetry[];
  readonly code?: string;
  readonly stdout?: string;
  readonly error?: string;
}

export function buildDebugReference(
  state: CallGraphState,
  nodeId: string | undefined
): string | undefined {
  const node = nodeId ? state.nodes[nodeId] : undefined;
  if (!node) {
    return undefined;
  }
  const stepError = [...node.steps]
    .reverse()
    .map((step) => step.llmException ?? step.replException)
    .find((error) => Boolean(error));
  return JSON.stringify({
    sessionId: state.sessionId,
    requestId: node.requestId,
    invokeId: node.invokeId ?? node.id,
    parentInvokeId: node.parentInvokeId ?? node.parentId ?? null,
    depth: node.depth,
    model: node.model ?? null,
    status: node.status,
    durationMs: node.durationMs,
    tokens: {
      prompt: node.promptTokens,
      completion: node.completionTokens,
      cached: node.cachedTokens
    },
    costUsd: node.costUsd,
    error: node.exception ?? stepError ?? null
  });
}

export function filterTraceEvents(
  events: readonly JazTraceEvent[],
  scope: TraceScope,
  selectedNodeId: string | undefined
): readonly JazTraceEvent[] {
  if (scope === "all" || !selectedNodeId) {
    return events;
  }
  return events.filter((event) => event.invokeId === selectedNodeId);
}

export function buildWireTurns(
  events: readonly JazTraceEvent[]
): readonly WireTurn[] {
  const turns = new Map<string, MutableWireTurn>();
  const orderedKeys: string[] = [];

  for (const event of events) {
    if (event.span !== "llm_query" && event.span !== "repl_exec") {
      continue;
    }
    const iteration = event.iteration ?? 0;
    const key = `${event.invokeId}:${iteration}`;
    let turn = turns.get(key);
    if (!turn) {
      turn = {
        invokeId: event.invokeId,
        requestId: event.requestId,
        parentInvokeId: event.parentInvokeId,
        iteration,
        step: iteration + 1,
        model: event.model,
        promptTokens: 0,
        completionTokens: 0,
        elapsedMs: 0,
        status: "running",
        messages: [],
        retries: []
      };
      turns.set(key, turn);
      orderedKeys.push(key);
    }

    turn.model ??= event.model;
    turn.parentInvokeId ??= event.parentInvokeId;
    turn.elapsedMs = Math.max(turn.elapsedMs, event.elapsedMs || 0);
    turn.promptTokens = event.promptTokens ?? turn.promptTokens;
    turn.completionTokens = event.completionTokens ?? turn.completionTokens;
    if (event.messages?.length) {
      turn.messages = [...event.messages];
    }
    if (event.responseText !== undefined) {
      turn.responseText = event.responseText;
    }
    if (event.code !== undefined) {
      turn.code = event.code;
    }
    if (event.stdout !== undefined) {
      turn.stdout = event.stdout;
    }
    if (event.exception !== undefined && event.stage !== "retry") {
      turn.error = event.exception;
    }
    if (event.stage === "retry") {
      turn.retries.push({
        attempt: event.retryAttempt ?? turn.retries.length + 2,
        delayMs: event.retryDelayMs ?? 0,
        failureKind: event.failureKind ?? "Unknown",
        exception: event.exception
      });
      turn.status = "retry";
    } else if (event.stage === "complete" || event.stage === "exit") {
      turn.status = event.outcome ?? (event.exception ? "failed" : "completed");
    }
  }

  return orderedKeys
    .map((key) => turns.get(key))
    .filter((turn): turn is MutableWireTurn => turn !== undefined)
    .map((turn) => ({
      ...turn,
      messages: [...turn.messages],
      retries: [...turn.retries]
    }));
}

export function serializeMessagesExport(
  state: CallGraphState,
  events: readonly JazTraceEvent[],
  scope: TraceScope = "all"
): string {
  return `${JSON.stringify(
    {
      format: "jaz-messages-v1",
      sessionId: state.sessionId ?? null,
      scope,
      turns: buildWireTurns(events)
    },
    null,
    2
  )}\n`;
}

export function serializeNdjson(events: readonly JazTraceEvent[]): string {
  return events.length > 0
    ? `${events.map((event) => JSON.stringify(event)).join("\n")}\n`
    : "";
}

export function serializeAtif(
  state: CallGraphState,
  events: readonly JazTraceEvent[]
): string {
  const turns = buildWireTurns(events);
  const metrics = turns.reduce(
    (total, turn) => ({
      prompt: total.prompt + turn.promptTokens,
      completion: total.completion + turn.completionTokens,
      cost: total.cost
    }),
    { prompt: 0, completion: 0, cost: 0 }
  );
  return `${JSON.stringify(
    {
      schema_version: "ATIF-v1.7",
      trajectory_id: state.sessionId ?? "jaz-session",
      agent: {
        name: "jaz",
        version: "1.0",
        model_name: turns.find((turn) => turn.model)?.model ?? "unknown"
      },
      steps: turns.map((turn, index) => ({
        step_id: index + 1,
        timestamp:
          events.find(
            (event) =>
              event.invokeId === turn.invokeId &&
              (event.iteration ?? 0) === turn.iteration
          )?.timestampUtc ?? new Date(0).toISOString(),
        source: turn.responseText || turn.code ? "agent" : "user",
        message: turn.responseText ?? turn.code ?? turn.messages.at(-1)?.content ?? "",
        llm_call_count: turn.messages.length > 0 || turn.responseText !== undefined ? 1 : 0,
        metrics: {
          prompt_tokens: turn.promptTokens,
          completion_tokens: turn.completionTokens
        },
        extra: {
          invokeId: turn.invokeId,
          requestId: turn.requestId,
          parentInvokeId: turn.parentInvokeId,
          iteration: turn.iteration,
          outcome: {
            type: turn.status,
            result: turn.stdout,
            error: turn.error
          }
        }
      })),
      final_metrics: {
        total_prompt_tokens: metrics.prompt,
        total_completion_tokens: metrics.completion,
        total_cached_tokens: state.summary.totalCachedTokens,
        total_cost_usd: state.summary.totalCostUsd,
        total_steps: turns.length
      },
      extra: {
        source: state.summary.sourceLabel
      }
    },
    null,
    2
  )}\n`;
}

interface MutableWireTurn {
  invokeId: string;
  requestId: string;
  parentInvokeId?: string;
  iteration: number;
  step: number;
  model?: string;
  promptTokens: number;
  completionTokens: number;
  elapsedMs: number;
  status: JazOutcomeKind | string;
  messages: readonly TraceMessage[];
  responseText?: string;
  retries: WireRetry[];
  code?: string;
  stdout?: string;
  error?: string;
}
