import type {
  JazTraceEvent,
  WireTraceExtensionToWebviewMessage,
  WireTraceWebviewToExtensionMessage
} from "../protocol/types.js";
import {
  buildWireTurns,
  filterTraceEvents,
  serializeNdjson,
  type TraceScope,
  type WireTurn
} from "../protocol/traceArtifacts.js";
import { escapeHtml, formatDuration } from "./shared.js";

declare function acquireVsCodeApi(): {
  postMessage(message: WireTraceWebviewToExtensionMessage): void;
};

const vscodeApi = typeof acquireVsCodeApi === "function" ? acquireVsCodeApi() : null;

type WireTab = "messages" | "raw";
type SpanFilter = "all" | "llm" | "repl" | "errors";

interface WireViewState {
  rawEvents: readonly JazTraceEvent[];
  selectedNodeId?: string;
  sessionId?: string;
  tab: WireTab;
  scope: TraceScope;
  filter: SpanFilter;
  query: string;
}

const state: WireViewState = {
  rawEvents: [],
  selectedNodeId: undefined,
  sessionId: undefined,
  tab: "messages",
  scope: "selected",
  filter: "all",
  query: ""
};

const copyRegistry = new Map<string, { readonly text: string; readonly label: string }>();

function postToExtension(message: WireTraceWebviewToExtensionMessage): void {
  vscodeApi?.postMessage(message);
}

function copyKey(text: string, label: string): string {
  const key = `copy-${copyRegistry.size + 1}`;
  copyRegistry.set(key, { text, label });
  return key;
}

function renderCopyPill(label: string, value: string | undefined, className = ""): string {
  const shown = value && value.length > 0 ? value : "n/a";
  const key = copyKey(value ?? shown, label);
  return `<button type="button" class="copy-pill ${className}" data-copy-id="${key}" title="Copy ${escapeHtml(label)}: ${escapeHtml(shown)}"><span class="copy-pill-label">${escapeHtml(label)}</span><span class="copy-pill-value">${escapeHtml(shown)}</span></button>`;
}

function renderCopyButton(text: string, label: string, className = ""): string {
  const key = copyKey(text, label);
  return `<button type="button" class="copy-btn ${className}" data-copy-id="${key}" aria-label="Copy ${escapeHtml(label)}">Copy</button>`;
}

function announce(text: string): void {
  const region = document.getElementById("wire-live");
  if (region) {
    region.textContent = text;
  }
}

function render(): void {
  const root = document.getElementById("wire-app");
  if (!root) {
    return;
  }
  copyRegistry.clear();

  const scopedEvents = filterTraceEvents(
    state.rawEvents,
    state.scope,
    state.selectedNodeId
  );
  const rawCount = scopedEvents.length;
  root.innerHTML = `
    <div class="wire-shell">
      <header class="wire-toolbar">
        <div class="toolbar-row">
          <div class="segmented" role="tablist" aria-label="Trace view">
            <button type="button" role="tab" class="seg-btn${state.tab === "messages" ? " active" : ""}" data-tab="messages" aria-selected="${state.tab === "messages"}">[Wire Messages]</button>
            <button type="button" role="tab" class="seg-btn${state.tab === "raw" ? " active" : ""}" data-tab="raw" aria-selected="${state.tab === "raw"}">[Raw Trace (${rawCount})]</button>
          </div>
          <div class="segmented scope-group" role="group" aria-label="Trace scope">
            <button type="button" class="seg-btn${state.scope === "selected" ? " active" : ""}" data-scope="selected" aria-pressed="${state.scope === "selected"}">[Selected Node]</button>
            <button type="button" class="seg-btn${state.scope === "all" ? " active" : ""}" data-scope="all" aria-pressed="${state.scope === "all"}">[All Calls]</button>
          </div>
        </div>
        <div class="toolbar-row toolbar-secondary">
          <div class="segmented" role="group" aria-label="Span filter">
            ${(["all", "llm", "repl", "errors"] as const)
              .map(
                (filter) =>
                  `<button type="button" class="seg-btn${state.filter === filter ? " active" : ""}" data-filter="${filter}" aria-pressed="${state.filter === filter}">[${escapeHtml(filter === "llm" ? "LLM" : filter === "repl" ? "REPL" : filter === "errors" ? "Errors" : "All")}]</button>`
              )
              .join("")}
          </div>
          <label class="trace-search">
            <span class="sr-only">Search trace</span>
            <input id="trace-search" type="search" placeholder="Search trace" value="${escapeHtml(state.query)}" />
          </label>
          <div class="toolbar-actions">
            <button type="button" class="toolbar-btn" id="wire-copy-all">Copy</button>
            <button type="button" class="toolbar-btn primary" id="wire-export">Export...</button>
          </div>
        </div>
      </header>
      <div class="wire-session-row">
        ${renderCopyPill("Session", state.sessionId)}
        ${renderCopyPill("Request", scopedEvents[0]?.requestId)}
        <span class="scope-note">${state.scope === "selected" && state.selectedNodeId ? `Selected ${escapeHtml(state.selectedNodeId)}` : "All calls"}</span>
      </div>
      <main class="wire-content">
        ${state.tab === "messages" ? renderWireMessages(scopedEvents) : renderRawTrace(scopedEvents)}
      </main>
      <div id="wire-live" class="sr-only" aria-live="polite"></div>
    </div>
  `;
  bindEvents();
}

function renderWireMessages(events: readonly JazTraceEvent[]): string {
  let turns = [...buildWireTurns(events)];
  turns = turns.filter((turn) => turnMatchesFilter(turn, events));
  const query = state.query.trim().toLowerCase();
  if (query) {
    turns = turns.filter((turn) => JSON.stringify(turn).toLowerCase().includes(query));
  }
  if (turns.length === 0) {
    return `<div class="wire-empty"><strong>No wire turns match.</strong><span>Run a model call or change the scope and filters.</span><button type="button" class="toolbar-btn" id="open-call-graph">Open Call Graph</button></div>`;
  }
  return `<div class="wire-list">${turns.map(renderWireTurn).join("")}</div>`;
}

function renderWireTurn(turn: WireTurn): string {
  const tokenText = `${turn.promptTokens.toLocaleString()} → ${turn.completionTokens.toLocaleString()}`;
  const statusClass = normalizeStatusClass(turn.status);
  const messages = turn.messages
    .map((message) => {
      const isSystem = message.role === "system";
      const content = `<div class="message-body"><pre>${escapeHtml(message.content)}</pre></div>`;
      const meta = `${message.content.length.toLocaleString()} chars, about ${Math.ceil(message.content.length / 4).toLocaleString()} tokens`;
      if (isSystem) {
        return `<details class="message-card system-message"><summary><span class="role-badge">${escapeHtml(message.role)}</span><span class="message-meta">${meta}</span>${renderCopyButton(message.content, `${message.role} message`, "message-copy")}<span class="expand-label">Expand</span></summary><div class="message-expanded">${content}</div></details>`;
      }
      return `<article class="message-card"><header><span class="role-badge">${escapeHtml(message.role)}</span><span class="message-meta">${meta}</span>${renderCopyButton(message.content, `${message.role} message`, "message-copy")}</header>${content}</article>`;
    })
    .join("");

  const response = turn.responseText !== undefined
    ? `<section class="wire-section"><div class="section-heading"><h3>Response ← LLM</h3>${renderCopyButton(turn.responseText, "LLM response")}</div><pre class="response-pre">${escapeHtml(turn.responseText)}</pre></section>`
    : "";
  const repl = turn.code || turn.stdout || turn.error
    ? `<section class="wire-section repl-section"><div class="section-heading"><h3>REPL</h3></div>${turn.code ? `<div class="sub-block"><div class="sub-heading"><span>C# code</span>${renderCopyButton(turn.code, "REPL code")}</div><pre>${escapeHtml(turn.code)}</pre></div>` : ""}${turn.stdout ? `<div class="sub-block"><div class="sub-heading"><span>Stdout</span>${renderCopyButton(turn.stdout, "REPL stdout")}</div><pre>${escapeHtml(turn.stdout)}</pre></div>` : ""}${turn.error ? `<div class="sub-block error-block"><div class="sub-heading"><span>Exception</span>${renderCopyButton(turn.error, "REPL exception")}</div><pre>${escapeHtml(turn.error)}</pre></div>` : ""}</section>`
    : "";
  const retries = turn.retries.length > 0
    ? `<div class="retry-list">${turn.retries.map((retry) => `<div class="retry-warning"><strong>Retry ${retry.attempt}</strong><span>${escapeHtml(retry.failureKind)} after ${formatDuration(retry.delayMs)}</span>${retry.exception ? `<span>${escapeHtml(retry.exception)}</span>` : ""}</div>`).join("")}</div>`
    : "";

  return `
    <article class="wire-turn ${statusClass}" data-invoke-id="${escapeHtml(turn.invokeId)}">
      <header class="turn-header">
        <div class="turn-ids">
          ${renderCopyPill("Session", state.sessionId)}
          ${renderCopyPill("Request", turn.requestId)}
          ${renderCopyPill("Invoke ID", turn.invokeId)}
          ${renderCopyPill("Parent ID", turn.parentInvokeId ?? "none")}
          ${renderCopyPill("Step", String(turn.step))}
        </div>
        <div class="turn-metrics">
          ${renderCopyPill("Model", turn.model)}
          ${renderCopyPill("Tokens", tokenText)}
          ${renderCopyPill("Elapsed", formatDuration(turn.elapsedMs))}
          ${renderCopyPill("Status", turn.status, statusClass)}
        </div>
      </header>
      ${retries}
      <section class="wire-section">
        <div class="section-heading"><h3>Request → LLM</h3><span>${turn.messages.length} messages</span></div>
        <div class="message-list">${messages || `<div class="muted">No request messages were captured.</div>`}</div>
      </section>
      ${response}
      ${repl}
    </article>
  `;
}

function renderRawTrace(events: readonly JazTraceEvent[]): string {
  const query = state.query.trim().toLowerCase();
  const filtered = events.filter((event) => {
    if (state.filter === "llm" && event.span !== "llm_query") {
      return false;
    }
    if (state.filter === "repl" && event.span !== "repl_exec" && event.span !== "repl_user") {
      return false;
    }
    if (state.filter === "errors" && !event.exception && !event.failureKind) {
      return false;
    }
    return !query || JSON.stringify(event).toLowerCase().includes(query);
  });
  if (filtered.length === 0) {
    return `<div class="wire-empty"><strong>No raw events match.</strong><span>Change the scope, span filter, or search text.</span></div>`;
  }
  return `<div class="raw-list">${filtered.map(renderRawEvent).join("")}</div>`;
}

function renderRawEvent(event: JazTraceEvent): string {
  const payload = JSON.stringify(event, null, 2);
  const elapsed = `+${Math.round(event.elapsedMs)}ms`;
  const summary = eventSummary(event);
  const key = copyKey(payload, `raw event ${event.seq}`);
  return `
    <details class="raw-row">
      <summary>
        <span class="raw-seq mono">#${event.seq}</span>
        <span class="raw-time mono">${elapsed}</span>
        <span class="raw-stage">${escapeHtml(event.span)}.${escapeHtml(event.stage)}</span>
        ${renderCopyPill("Invoke ID", event.invokeId)}
        <span class="raw-parent mono">${escapeHtml(event.parentInvokeId ?? "root")}</span>
        <span class="raw-model mono">${escapeHtml(event.model ?? "")}</span>
        <span class="raw-summary">${escapeHtml(summary)}</span>
      </summary>
      <div class="raw-json">
        <div class="raw-json-header"><span>Event JSON</span><button type="button" class="copy-btn" data-copy-id="${key}">Copy JSON</button></div>
        <pre>${escapeHtml(payload)}</pre>
      </div>
    </details>
  `;
}

function eventSummary(event: JazTraceEvent): string {
  if (event.exception) {
    return event.exception.split(/\r?\n/)[0] ?? "Exception";
  }
  if (event.responseText) {
    return event.responseText.replace(/\s+/g, " ").slice(0, 140);
  }
  if (event.code) {
    return event.code.replace(/\s+/g, " ").slice(0, 140);
  }
  if (event.prompt) {
    return event.prompt.replace(/\s+/g, " ").slice(0, 140);
  }
  return event.outcome ?? event.stage;
}

function turnMatchesFilter(
  turn: WireTurn,
  events: readonly JazTraceEvent[]
): boolean {
  const turnEvents = events.filter(
    (event) =>
      event.invokeId === turn.invokeId &&
      (event.iteration ?? 0) === turn.iteration
  );
  if (state.filter === "all") {
    return true;
  }
  if (state.filter === "errors") {
    return turnEvents.some((event) => Boolean(event.exception || event.failureKind)) ||
      /failed|raised|aborted/.test(turn.status);
  }
  if (state.filter === "llm") {
    return turnEvents.some((event) => event.span === "llm_query");
  }
  return turnEvents.some((event) => event.span === "repl_exec");
}

function normalizeStatusClass(status: string): string {
  if (/failed|raised|aborted/.test(status)) {
    return "is-error";
  }
  if (/retry|cancelled/.test(status)) {
    return "is-warn";
  }
  if (status === "running") {
    return "is-running";
  }
  return "is-ok";
}

function bindEvents(): void {
  document.querySelectorAll<HTMLButtonElement>("[data-tab]").forEach((button) => {
    button.addEventListener("click", () => {
      state.tab = (button.dataset.tab ?? "messages") as WireTab;
      render();
    });
  });
  document.querySelectorAll<HTMLButtonElement>("[data-scope]").forEach((button) => {
    button.addEventListener("click", () => {
      state.scope = (button.dataset.scope ?? "selected") as TraceScope;
      render();
    });
  });
  document.querySelectorAll<HTMLButtonElement>("[data-filter]").forEach((button) => {
    button.addEventListener("click", () => {
      state.filter = (button.dataset.filter ?? "all") as SpanFilter;
      render();
    });
  });
  document.getElementById("trace-search")?.addEventListener("input", (event) => {
    state.query = (event.target as HTMLInputElement).value;
    renderPreservingSearchFocus();
  });
  document.getElementById("wire-export")?.addEventListener("click", () => {
    postToExtension({ type: "exportTrace", scope: state.scope });
  });
  document.getElementById("wire-copy-all")?.addEventListener("click", (event) => {
    const button = event.currentTarget as HTMLButtonElement;
    const scopedEvents = filterTraceEvents(state.rawEvents, state.scope, state.selectedNodeId);
    const text = state.tab === "raw"
      ? serializeNdjson(scopedEvents)
      : JSON.stringify({
          sessionId: state.sessionId,
          turns: buildWireTurns(scopedEvents)
        }, null, 2);
    copyText(text, state.tab === "raw" ? "raw trace" : "wire messages", button);
  });
  document.getElementById("open-call-graph")?.addEventListener("click", () => {
    postToExtension({ type: "openCallGraph" });
  });
  document.querySelectorAll<HTMLButtonElement>("[data-copy-id]").forEach((button) => {
    button.addEventListener("click", (event) => {
      event.stopPropagation();
      const entry = copyRegistry.get(button.dataset.copyId ?? "");
      if (entry) {
        copyText(entry.text, entry.label, button);
      }
    });
  });
}

function renderPreservingSearchFocus(): void {
  const cursor = (document.getElementById("trace-search") as HTMLInputElement | null)?.selectionStart;
  render();
  const input = document.getElementById("trace-search") as HTMLInputElement | null;
  input?.focus();
  if (cursor !== null && cursor !== undefined) {
    input?.setSelectionRange(cursor, cursor);
  }
}

function copyText(text: string, label: string, button: HTMLButtonElement): void {
  postToExtension({ type: "copyText", text, label });
  if (navigator.clipboard?.writeText) {
    void navigator.clipboard.writeText(text).catch(() => {});
  }
  const original = button.dataset.copyOriginal ?? button.textContent ?? "Copy";
  button.dataset.copyOriginal = original;
  button.textContent = "Copied";
  button.classList.add("copied");
  announce(`Copied ${label}`);
  window.setTimeout(() => {
    if (button.isConnected) {
      button.textContent = original;
      button.classList.remove("copied");
    }
  }, 1500);
}

window.addEventListener("message", (event: MessageEvent<WireTraceExtensionToWebviewMessage>) => {
  const msg = event.data;
  if (!msg || msg.type !== "state") {
    return;
  }
  state.rawEvents = msg.rawEvents;
  state.sessionId = msg.state.sessionId;
  state.selectedNodeId = msg.selectedNodeId ?? msg.state.selectedNodeId;
  render();
});

render();
postToExtension({ type: "ready" });
