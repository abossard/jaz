export type JazBackendKind = "vscode-lm" | "copilot" | "foundry" | "mock";

export type JazSpanKind = "invoke" | "llm_query" | "repl_exec" | "repl_user";

export type JazStageKind = "enter" | "send" | "complete" | "retry" | "exit";

export type JazOutcomeKind =
  | "running"
  | "completed"
  | "raised"
  | "aborted"
  | "failed"
  | "cancelled"
  | "retry";

export interface TraceMessage {
  readonly role: "system" | "user" | "assistant" | string;
  readonly content: string;
  readonly provenance?: string;
}

export interface JazTraceEvent {
  readonly type: "event";
  readonly seq: number;
  readonly sessionId?: string;
  readonly requestId: string;
  readonly invokeId: string;
  readonly parentInvokeId?: string;
  readonly parentReplIteration?: number;
  readonly depth: number;
  readonly iteration?: number;
  readonly span: JazSpanKind;
  readonly stage: JazStageKind;
  readonly timestampUtc: string;
  readonly elapsedMs: number;
  readonly model?: string;
  readonly promptTokens?: number;
  readonly completionTokens?: number;
  readonly cachedTokens?: number;
  readonly costUsd?: number;
  readonly messages?: readonly TraceMessage[];
  readonly responseText?: string;
  readonly code?: string;
  readonly stdout?: string;
  readonly exception?: string;
  readonly outcome?: string;
  readonly returnValue?: string;
  readonly prompt?: string;
  readonly target?: string;
  readonly returnType?: string;
  readonly retryAttempt?: number;
  readonly retryDelayMs?: number;
  readonly failureKind?: string;
}

export interface StdioError {
  readonly code: string;
  readonly message: string;
  readonly detail?: string;
}

export interface StdioResponseMessage<T = unknown> {
  readonly type: "response";
  readonly id: string;
  readonly result?: T;
  readonly error?: StdioError;
}

export interface LmCompleteParams {
  readonly model?: string;
  readonly requestId?: string;
  readonly messages: readonly TraceMessage[];
}

export interface LmCompleteResult {
  readonly content: string;
  readonly model?: string;
  readonly promptTokens?: number;
  readonly completionTokens?: number;
  readonly cachedTokens?: number;
  readonly costUsd?: number;
}

export interface StdioHostRequestMessage {
  readonly type: "host_request";
  readonly id: string;
  readonly method: "lm_complete" | string;
  readonly params?: LmCompleteParams;
}

export interface StdioHostResponseMessage {
  readonly type: "host_response";
  readonly id: string;
  readonly result?: LmCompleteResult;
  readonly error?: StdioError;
}

export type StdioStdoutMessage =
  | StdioResponseMessage
  | JazTraceEvent
  | StdioHostRequestMessage;

export interface InitializeResult {
  readonly protocolVersion: string;
  readonly runtimeVersion: string;
  readonly cliVersion: string;
  readonly backend: JazBackendKind;
  readonly model: string;
  readonly capabilities: readonly string[];
  readonly maxCost?: number;
  readonly maxIterations?: number;
}

export interface ConfigureParams {
  readonly backend?: JazBackendKind;
  readonly model?: string;
  readonly endpoint?: string;
  readonly apiKey?: string;
  readonly maxCost?: number;
  readonly maxIterations?: number;
  readonly clearMaxCost?: boolean;
  readonly clearMaxIterations?: boolean;
}

export interface ConfigureResult {
  readonly backend: JazBackendKind;
  readonly model: string;
  readonly endpoint?: string;
  readonly maxCost?: number;
  readonly maxIterations?: number;
}

export interface ExecuteCSharpParams {
  readonly code: string;
}

export interface ExecuteCSharpResult {
  readonly requestId: string;
  readonly stdout: string;
  readonly value?: string;
  readonly typeName?: string;
  readonly error?: string;
  readonly durationMs: number;
  readonly succeeded: boolean;
}

export interface InvokeAgentParams {
  readonly prompt: string;
  readonly target?: string;
  readonly returnType?: string;
  readonly maxIterations?: number;
  readonly maxCost?: number;
}

export interface InvokeAgentResult {
  readonly requestId: string;
  readonly invokeId?: string;
  readonly value?: string;
  readonly typeName?: string;
  readonly target?: string;
  readonly returnType?: string;
  readonly outcome: string;
  readonly error?: string;
  readonly durationMs: number;
  readonly steps: number;
  readonly promptTokens: number;
  readonly completionTokens: number;
  readonly cachedTokens: number;
  readonly costUsd: number;
}

export interface CancelResult {
  readonly requestId: string;
  readonly cancelled: boolean;
}

export interface VariableSummary {
  readonly name: string;
  readonly typeName: string;
  readonly preview: string;
  readonly truncated: boolean;
}

export interface ListVarsResult {
  readonly variables: readonly VariableSummary[];
}

export interface InspectVarResult {
  readonly name: string;
  readonly typeName: string;
  readonly value: string;
  readonly truncated: boolean;
  readonly error?: string;
}

export interface ClearConversationResult {
  readonly cleared: boolean;
  readonly preservedVarCount: number;
}

export interface ResetVarsResult {
  readonly reset: boolean;
  readonly clearedVarCount: number;
}

export interface ModelDescriptor {
  readonly id: string;
  readonly name: string;
}

export interface ListModelsResult {
  readonly backend: string;
  readonly models: readonly ModelDescriptor[];
}

export interface LoadTraceResult {
  readonly path: string;
  readonly format: "jsonl" | "atif-v1.7" | string;
  readonly sessionId?: string;
  readonly events: readonly JazTraceEvent[];
}

export interface ShutdownResult {
  readonly shuttingDown: boolean;
}

export interface CallGraphRetry {
  readonly attempt: number;
  readonly delayMs: number;
  readonly failureKind: string;
  readonly exception?: string;
  readonly timestampUtc: string;
}

export interface CallGraphStep {
  readonly iteration: number;
  readonly model?: string;
  readonly llmStatus: JazOutcomeKind;
  readonly llmDurationMs: number;
  readonly promptTokens: number;
  readonly completionTokens: number;
  readonly cachedTokens: number;
  readonly costUsd: number;
  readonly messages: readonly TraceMessage[];
  readonly responseText?: string;
  readonly llmException?: string;
  readonly retries: readonly CallGraphRetry[];
  readonly replStatus: JazOutcomeKind;
  readonly replDurationMs: number;
  readonly code?: string;
  readonly stdout?: string;
  readonly replReturnValue?: string;
  readonly replException?: string;
}

export interface CallGraphNode {
  readonly id: string;
  readonly invokeId: string;
  readonly kind: "invoke" | "repl_user";
  readonly requestId: string;
  readonly parentId?: string;
  readonly parentInvokeId?: string;
  readonly parentReplIteration?: number;
  readonly childIds: readonly string[];
  readonly depth: number;
  readonly status: JazOutcomeKind;
  readonly label: string;
  readonly prompt?: string;
  readonly model?: string;
  readonly target?: string;
  readonly returnType?: string;
  readonly returnValue?: string;
  readonly exception?: string;
  readonly code?: string;
  readonly stdout?: string;
  readonly startedAt: string;
  readonly endedAt?: string;
  readonly durationMs: number;
  readonly promptTokens: number;
  readonly completionTokens: number;
  readonly cachedTokens: number;
  readonly costUsd: number;
  readonly retryCount: number;
  readonly errorCount: number;
  readonly steps: readonly CallGraphStep[];
  readonly order: number;
}

export interface CallGraphEdge {
  readonly id: string;
  readonly fromId: string;
  readonly toId: string;
  readonly iteration?: number;
  readonly parallelGroupSize: number;
}

export interface SessionSummary {
  readonly totalNodes: number;
  readonly rootCount: number;
  readonly maxDepth: number;
  readonly runningCount: number;
  readonly errorCount: number;
  readonly retryCount: number;
  readonly totalSteps: number;
  readonly totalPromptTokens: number;
  readonly totalCompletionTokens: number;
  readonly totalCachedTokens: number;
  readonly totalCostUsd: number;
  readonly totalDurationMs: number;
  readonly sourceLabel: string;
}

export interface CallGraphState {
  readonly sessionId?: string;
  readonly nodes: Readonly<Record<string, CallGraphNode>>;
  readonly rootIds: readonly string[];
  readonly edges: readonly CallGraphEdge[];
  readonly summary: SessionSummary;
  readonly selectedNodeId?: string;
  readonly lastSeq: number;
}

export type ExtensionToWebviewMessage =
  | { readonly type: "state"; readonly state: CallGraphState; readonly selectedNodeId?: string }
  | { readonly type: "focusNode"; readonly nodeId: string }
  | { readonly type: "selectNode"; readonly nodeId?: string };

export type WebviewToExtensionMessage =
  | { readonly type: "ready" }
  | { readonly type: "openTrace" }
  | { readonly type: "exportTrace" }
  | { readonly type: "liveSession" }
  | { readonly type: "clearTrace" }
  | { readonly type: "newRepl" }
  | { readonly type: "openTutorial" }
  | { readonly type: "dropTraceContent"; readonly fileName: string; readonly content: string }
  | { readonly type: "selectNode"; readonly nodeId?: string; readonly revealInspector?: boolean };

export type InspectorExtensionToWebviewMessage =
  | { readonly type: "state"; readonly state: CallGraphState; readonly selectedNodeId?: string };

export type InspectorWebviewToExtensionMessage =
  | { readonly type: "ready" }
  | { readonly type: "selectNode"; readonly nodeId: string }
  | { readonly type: "focusNode"; readonly nodeId: string }
  | { readonly type: "copyText"; readonly text: string; readonly label?: string };

export type WireTraceExtensionToWebviewMessage =
  | {
      readonly type: "state";
      readonly state: CallGraphState;
      readonly rawEvents: readonly JazTraceEvent[];
      readonly selectedNodeId?: string;
    };

export type WireTraceWebviewToExtensionMessage =
  | { readonly type: "ready" }
  | { readonly type: "selectNode"; readonly nodeId?: string }
  | { readonly type: "copyText"; readonly text: string; readonly label?: string }
  | { readonly type: "exportTrace"; readonly scope: "selected" | "all" }
  | { readonly type: "openCallGraph" };
