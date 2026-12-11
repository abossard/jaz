import type {
  CallGraphNode,
  CallGraphState,
  CallGraphStep,
  InspectorExtensionToWebviewMessage,
  InspectorWebviewToExtensionMessage
} from "../protocol/types.js";
import { createEmptyCallGraphState } from "../protocol/traceReducer.js";
import { buildDebugReference } from "../protocol/traceArtifacts.js";
import {
  buildBreadcrumb,
  deduplicateStdoutAndError,
  escapeHtml,
  formatCost,
  formatDuration,
  formatTokens,
  isStepError,
  shouldStepExpandByDefault,
  statusClass,
  truncateText
} from "./shared.js";

declare function acquireVsCodeApi(): {
  postMessage(message: InspectorWebviewToExtensionMessage): void;
  getState(): unknown;
  setState(state: unknown): void;
};

const vscodeApi = typeof acquireVsCodeApi === "function" ? acquireVsCodeApi() : null;

interface InspectorViewState {
  graph: CallGraphState;
  selectedNodeId?: string;
}

const state: InspectorViewState = {
  graph: createEmptyCallGraphState("Live Session"),
  selectedNodeId: undefined
};

const copyRegistry = new Map<string, { readonly text: string; readonly label: string }>();

function postToExtension(message: InspectorWebviewToExtensionMessage): void {
  vscodeApi?.postMessage(message);
}

function announce(text: string): void {
  const region = document.getElementById("inspector-live");
  if (region) {
    region.textContent = text;
  }
}

function selectNodeLocal(nodeId: string): void {
  if (!state.graph.nodes[nodeId]) {
    return;
  }
  state.selectedNodeId = nodeId;
  postToExtension({ type: "selectNode", nodeId });
  render();
}

function renderCopyPill(label: string, value: string | undefined): string {
  const copyId = `copy-${copyRegistry.size + 1}`;
  const display = value || "n/a";
  copyRegistry.set(copyId, { text: value ?? display, label });
  return `
    <button type="button" class="id-pill" data-copy-id="${copyId}" title="Copy ${escapeHtml(label)}: ${escapeHtml(display)}">
      <span class="id-pill-label">${escapeHtml(label)}</span>
      <span class="id-pill-value mono">${escapeHtml(display)}</span>
    </button>
  `;
}

function render(): void {
  const root = document.getElementById("inspector-app");
  if (!root) {
    return;
  }

  copyRegistry.clear();
  const nodeId = state.selectedNodeId ?? state.graph.selectedNodeId;
  const node = nodeId ? state.graph.nodes[nodeId] : undefined;

  if (!node) {
    root.innerHTML = `
      <div class="insp-shell">
        <div class="insp-empty">
          <div class="insp-empty-title">No call selected</div>
          <div class="insp-empty-copy">Click any row in JAZ Call Graph or Call Hierarchy to inspect prompts, generated C# code, outputs, and errors.</div>
        </div>
        <div id="inspector-live" class="sr-only" aria-live="polite"></div>
      </div>
    `;
    return;
  }

  const trail = buildBreadcrumb(state.graph, node.id);
  const breadcrumbHtml = trail
    .map((crumb, index) => {
      const isLast = index === trail.length - 1;
      const shortLabel = truncateText(crumb.label, 28);
      const sep = index > 0 ? `<span class="crumb-sep" aria-hidden="true">›</span>` : "";
      if (isLast) {
        return `${sep}<span class="crumb crumb-current" aria-current="page" title="${escapeHtml(crumb.label)}">${escapeHtml(shortLabel)}</span>`;
      }
      return `${sep}<button type="button" class="crumb crumb-btn" data-jump-id="${escapeHtml(crumb.id)}" title="${escapeHtml(crumb.label)}">${escapeHtml(shortLabel)}</button>`;
    })
    .join("");

  const parentNode = node.parentId ? state.graph.nodes[node.parentId] : undefined;
  const childNodes = node.childIds
    .map((cid) => state.graph.nodes[cid])
    .filter((child): child is CallGraphNode => child !== undefined);

  const tokens = node.promptTokens + node.completionTokens;
  const tokenText = node.cachedTokens > 0
    ? `${tokens.toLocaleString()} (${node.cachedTokens.toLocaleString()} cached)`
    : tokens.toLocaleString();
  const latestStep = node.steps.length > 0 ? String(node.steps.length) : "n/a";
  const debugReference = buildDebugReference(state.graph, node.id) ?? "";
  const debugCopyId = `copy-${copyRegistry.size + 1}`;
  if (debugReference) {
    copyRegistry.set(debugCopyId, {
      text: debugReference,
      label: "debug reference"
    });
  }

  const metaHtml = `
    <div class="id-strip" role="group" aria-label="Investigation identifiers">
      ${renderCopyPill("Session", state.graph.sessionId)}
      ${renderCopyPill("Request", node.requestId)}
      ${renderCopyPill("Invoke ID", node.invokeId ?? node.id)}
      ${renderCopyPill("Parent ID", node.parentInvokeId ?? node.parentId)}
      ${renderCopyPill("Step", latestStep)}
    </div>
    <div class="meta-strip" role="list" aria-label="Call metadata">
      <div class="meta-item" role="listitem"><span class="k">Depth</span><span class="v mono">${node.depth}</span></div>
      <div class="meta-item" role="listitem"><span class="k">Duration</span><span class="v mono">${formatDuration(node.durationMs)}</span></div>
      <div class="meta-item" role="listitem"><span class="k">Tokens</span><span class="v mono">${escapeHtml(tokenText)}</span></div>
      <div class="meta-item" role="listitem"><span class="k">Cost</span><span class="v mono">${formatCost(node.costUsd)}</span></div>
      <div class="meta-item" role="listitem"><span class="k">Model</span><span class="v mono">${escapeHtml(node.model ?? "n/a")}</span></div>
    </div>
  `;

  const linksSectionHtml =
    parentNode || childNodes.length > 0
      ? `<section class="insp-section" aria-label="Related calls">
           <div class="rel-links">
             ${
               parentNode
                 ? `<button type="button" class="rel-chip rel-parent ${statusClass(parentNode.status)}" data-jump-id="${escapeHtml(parentNode.id)}" title="Jump to parent call">
                      <span class="rel-tag">Parent</span>
                      <span class="rel-label">${escapeHtml(truncateText(parentNode.label, 34))}</span>
                    </button>`
                 : ""
             }
             ${childNodes
               .map(
                 (child) =>
                   `<button type="button" class="rel-chip rel-child ${statusClass(child.status)}" data-jump-id="${escapeHtml(child.id)}" title="Jump to child call">
                      <span class="rel-dot ${statusClass(child.status)}"></span>
                      <span class="rel-label">${escapeHtml(truncateText(child.label, 30))}</span>
                      <span class="rel-dur mono">${formatDuration(child.durationMs)}</span>
                    </button>`
               )
               .join("")}
           </div>
         </section>`
      : "";

  let contentHtml = "";
  if (node.kind === "repl_user") {
    const deduped = deduplicateStdoutAndError(node.stdout, node.exception);
    contentHtml = `
      ${node.code ? renderCopyBlock("C# Code", node.code, "code") : ""}
      ${deduped.stdout ? renderCopyBlock("REPL Stdout", deduped.stdout, "stdout") : ""}
      ${node.returnValue !== undefined ? renderCopyBlock("Result", node.returnValue, "value") : ""}
      ${deduped.error ? renderCopyBlock("REPL Error", deduped.error, "error") : ""}
    `;
  } else {
    const totalSteps = node.steps.length;
    const stepsHtml =
      totalSteps === 0
        ? `<div class="muted">No LLM or REPL steps recorded yet.</div>`
        : node.steps
            .map((step, index) => renderCollapsibleStep(step, index, totalSteps))
            .join("");

    contentHtml = `
      ${node.prompt ? renderCopyBlock("Prompt", node.prompt, "text") : ""}
      ${node.returnValue !== undefined ? renderCopyBlock(`Return Value${node.returnType ? ` (${node.returnType})` : ""}`, node.returnValue, "value") : ""}
      ${node.exception ? renderCopyBlock("Invoke Error", node.exception, "error") : ""}
      <section class="insp-section" aria-label="Execution steps">
        <div class="section-header">
          <span class="section-title">Steps (${totalSteps})</span>
          <span class="section-hint">Failing and latest steps open by default</span>
        </div>
        <div class="steps-list">${stepsHtml}</div>
      </section>
    `;
  }

  root.innerHTML = `
    <div class="insp-shell">
      <nav class="breadcrumb" aria-label="Call breadcrumb">${breadcrumbHtml}</nav>
      <header class="insp-header">
        <div class="insp-title-row">
          <span class="status-badge ${statusClass(node.status)}">${escapeHtml(node.status)}</span>
          <h1 class="insp-title" title="${escapeHtml(node.label)}">${escapeHtml(node.label)}</h1>
        </div>
        <div class="insp-actions">
          <button type="button" class="btn-focus" data-copy-id="${debugCopyId}" aria-label="Copy debug reference">Copy Debug Ref</button>
          <button type="button" class="btn-focus" id="btn-focus-graph" title="Focus this call in JAZ Call Graph">Focus Graph</button>
        </div>
      </header>
      ${metaHtml}
      <div class="insp-body">
        ${linksSectionHtml}
        ${contentHtml}
      </div>
      <div id="inspector-live" class="sr-only" aria-live="polite"></div>
    </div>
  `;

  bindEvents(node.id);
  announce(`Inspecting ${node.label}`);
}

function renderCollapsibleStep(
  step: CallGraphStep,
  index: number,
  totalSteps: number
): string {
  const expanded = shouldStepExpandByDefault(step, index, totalSteps);
  const failed = isStepError(step);
  const deduped = deduplicateStdoutAndError(step.stdout, step.replException);

  const retryHtml =
    step.retries.length > 0
      ? `<div class="retry-box">
           <div class="retry-heading">LLM Retries (${step.retries.length})</div>
           ${step.retries
             .map(
               (r) =>
                 `<div class="retry-row">Attempt #${r.attempt} · ${escapeHtml(r.failureKind)} · wait ${formatDuration(r.delayMs)}${r.exception ? `: ${escapeHtml(r.exception)}` : ""}</div>`
             )
             .join("")}
         </div>`
      : "";

  const messagesHtml =
    step.messages.length > 0
      ? `<details class="fold">
           <summary>LLM Messages (${step.messages.length})</summary>
           <div class="msg-list">
             ${step.messages
               .map(
                 (m) =>
                   `<div class="msg-item"><span class="msg-role">${escapeHtml(m.role)}</span><pre class="code-pre">${escapeHtml(m.content)}</pre></div>`
               )
               .join("")}
           </div>
         </details>`
      : "";

  const hasDistinctReplCode = Boolean(step.code && step.code !== step.responseText);

  return `
    <details class="step-details${failed ? " is-step-error" : ""}" data-step-iter="${step.iteration}"${expanded ? " open" : ""}>
      <summary class="step-summary">
        <span class="step-summary-left">
          <span class="step-dot ${failed ? "is-error" : "is-ok"}"></span>
          <span class="step-num">Step ${step.iteration + 1}</span>
          ${step.retries.length > 0 ? `<span class="mini-pill pill-retry">${step.retries.length}R</span>` : ""}
          ${failed ? `<span class="mini-pill pill-error">ERR</span>` : ""}
        </span>
        <span class="step-meta mono">LLM ${formatDuration(step.llmDurationMs)} · REPL ${formatDuration(step.replDurationMs)} · ${formatTokens(step.promptTokens, step.completionTokens)}</span>
      </summary>
      <div class="step-body">
        ${retryHtml}
        ${messagesHtml}
        ${step.responseText ? renderCopyBlock("Code / LLM Response", step.responseText, "code") : ""}
        ${step.llmException ? renderCopyBlock("LLM Error", step.llmException, "error") : ""}
        ${hasDistinctReplCode && step.code ? renderCopyBlock("REPL Code", step.code, "code") : ""}
        ${deduped.stdout ? renderCopyBlock("REPL Stdout", deduped.stdout, "stdout") : ""}
        ${step.replReturnValue !== undefined ? renderCopyBlock("REPL Return", step.replReturnValue, "value") : ""}
        ${deduped.error ? renderCopyBlock("REPL Error", deduped.error, "error") : ""}
      </div>
    </details>
  `;
}

function renderCopyBlock(
  title: string,
  content: string,
  kind: "code" | "stdout" | "value" | "error" | "text"
): string {
  const copyId = `copy-${copyRegistry.size + 1}`;
  copyRegistry.set(copyId, { text: content, label: title });

  return `
    <div class="block block-${kind}" data-block-title="${escapeHtml(title)}">
      <div class="block-header">
        <span class="block-title">${escapeHtml(title)}</span>
        <button type="button" class="copy-btn" data-copy-id="${copyId}" aria-label="Copy ${escapeHtml(title)}">Copy</button>
      </div>
      <pre class="code-pre">${escapeHtml(content)}</pre>
    </div>
  `;
}

function bindEvents(currentNodeId: string): void {
  document.getElementById("btn-focus-graph")?.addEventListener("click", () => {
    postToExtension({ type: "focusNode", nodeId: currentNodeId });
  });

  document.querySelectorAll<HTMLButtonElement>("[data-jump-id]").forEach((btn) => {
    btn.addEventListener("click", () => {
      const targetId = btn.dataset.jumpId;
      if (targetId) {
        selectNodeLocal(targetId);
      }
    });
  });

  document.querySelectorAll<HTMLButtonElement>("[data-copy-id]").forEach((btn) => {
    btn.addEventListener("click", () => {
      const copyId = btn.dataset.copyId;
      if (!copyId) {
        return;
      }
      const entry = copyRegistry.get(copyId);
      if (!entry) {
        return;
      }
      postToExtension({ type: "copyText", text: entry.text, label: entry.label });
      if (navigator.clipboard && typeof navigator.clipboard.writeText === "function") {
        void navigator.clipboard.writeText(entry.text).catch(() => {});
      }
      const originalHtml = btn.innerHTML;
      btn.textContent = "Copied";
      btn.classList.add("copied");
      announce(`Copied ${entry.label}`);
      setTimeout(() => {
        btn.innerHTML = originalHtml;
        btn.classList.remove("copied");
      }, 1500);
    });
  });
}

window.addEventListener("message", (event: MessageEvent<InspectorExtensionToWebviewMessage>) => {
  const msg = event.data;
  if (!msg || typeof msg !== "object") {
    return;
  }
  if (msg.type === "state") {
    state.graph = msg.state;
    state.selectedNodeId = msg.selectedNodeId ?? msg.state.selectedNodeId;
    render();
  }
});

render();
postToExtension({ type: "ready" });
