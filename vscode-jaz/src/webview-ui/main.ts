import type {
  CallGraphState,
  ExtensionToWebviewMessage,
  WebviewToExtensionMessage
} from "../protocol/types.js";
import { createEmptyCallGraphState } from "../protocol/traceReducer.js";
import {
  computeGraphLayout,
  computeHealthyCollapsibleIds,
  computeTreeRows,
  type GraphLayout,
  type PositionedNode,
  type StatusFilter,
  type TreeLayout,
  type TreeRow
} from "./layout.js";
import {
  escapeHtml,
  formatCost,
  formatDuration,
  formatTokens,
  statusClass,
  truncateText
} from "./shared.js";

declare function acquireVsCodeApi(): {
  postMessage(message: WebviewToExtensionMessage): void;
  getState(): unknown;
  setState(state: unknown): void;
};

const vscodeApi = typeof acquireVsCodeApi === "function" ? acquireVsCodeApi() : null;

type ViewMode = "tree" | "graph";

interface ViewState {
  graph: CallGraphState;
  viewMode: ViewMode;
  selectedNodeId?: string;
  collapsedIds: Set<string>;
  statusFilter: StatusFilter;
  searchQuery: string;
  matchCursor: number;
  errorCursor: number;
  menuOpen: boolean;
  zoom: number;
  panX: number;
  panY: number;
  hasAutoFit: boolean;
}

const state: ViewState = {
  graph: createEmptyCallGraphState("Live Session"),
  viewMode: "tree",
  selectedNodeId: undefined,
  collapsedIds: new Set<string>(),
  statusFilter: "all",
  searchQuery: "",
  matchCursor: -1,
  errorCursor: -1,
  menuOpen: false,
  zoom: 1,
  panX: 0,
  panY: 0,
  hasAutoFit: false
};

let currentTree: TreeLayout = computeTreeRows(
  state.graph,
  state.collapsedIds,
  state.statusFilter,
  state.searchQuery
);

let currentLayout: GraphLayout = computeGraphLayout(
  state.graph,
  state.collapsedIds,
  state.statusFilter,
  state.searchQuery
);

let isPanning = false;
let panOriginX = 0;
let panOriginY = 0;
let panStartX = 0;
let panStartY = 0;
let dragDepth = 0;

function postToExtension(message: WebviewToExtensionMessage): void {
  vscodeApi?.postMessage(message);
}

function announce(text: string): void {
  const region = document.getElementById("live-status");
  if (region) {
    region.textContent = text;
  }
}

function clamp(v: number, min: number, max: number): number {
  return Math.max(min, Math.min(max, v));
}

function isFilterActive(): boolean {
  return state.statusFilter !== "all" || state.searchQuery.trim().length > 0;
}

function mountShell(): void {
  const app = document.getElementById("app");
  if (!app) {
    return;
  }

  app.innerHTML = `
    <div class="shell" id="shell">
      <header class="toolbar" role="toolbar" aria-label="Call graph controls">
        <div class="search-box">
          <svg class="icon" viewBox="0 0 16 16" aria-hidden="true"><circle cx="7" cy="7" r="4.5"/><path d="M10.5 10.5L14 14"/></svg>
          <input id="search-input" type="search" placeholder="Filter..." aria-label="Filter calls" />
        </div>
        <div class="segmented filter-group" role="group" aria-label="Status filter">
          <button type="button" class="seg-btn active" data-filter="all" aria-pressed="true" id="btn-filter-all">All</button>
          <button type="button" class="seg-btn" data-filter="errors" aria-pressed="false" id="btn-filter-errors">Err 0</button>
          <button type="button" class="seg-btn" data-filter="retries" aria-pressed="false" id="btn-filter-retries">Ret 0</button>
        </div>
        <div class="stepper-group" role="group" aria-label="Step matches">
          <button type="button" class="step-btn" id="btn-prev-match" aria-label="Previous match" title="Previous match" disabled>◀</button>
          <button type="button" class="step-btn" id="btn-next-match" aria-label="Next match" title="Next match" disabled>▶</button>
        </div>
        <div class="segmented view-group" role="group" aria-label="View mode">
          <button type="button" class="seg-btn active" data-view="tree" aria-pressed="true" id="btn-view-tree" title="Tree view (T)">[Tree]</button>
          <button type="button" class="seg-btn" data-view="graph" aria-pressed="false" id="btn-view-graph" title="Graph view (G)">[Graph]</button>
        </div>
        <div class="menu-wrap">
          <button type="button" class="menu-trigger" id="btn-more-menu" aria-haspopup="menu" aria-expanded="false" aria-label="More actions" title="More actions">···</button>
          <div class="overflow-menu" id="overflow-menu" role="menu" hidden>
            <button type="button" class="menu-item" role="menuitem" id="menu-collapse-healthy">Collapse Healthy</button>
            <button type="button" class="menu-item" role="menuitem" id="menu-expand-all">Expand All</button>
            <button type="button" class="menu-item" role="menuitem" id="menu-collapse-all">Collapse All</button>
            <div class="menu-sep" role="separator"></div>
            <button type="button" class="menu-item" role="menuitem" id="menu-open-trace">Open Trace</button>
            <button type="button" class="menu-item" role="menuitem" id="menu-export-trace">Export Trace / Wire Log</button>
            <button type="button" class="menu-item" role="menuitem" id="menu-live-session">Live Session</button>
            <button type="button" class="menu-item menu-item-danger" role="menuitem" id="menu-clear">Clear</button>
          </div>
        </div>
      </header>

      <section class="summary-strip" id="summary-strip" aria-label="Trace summary"></section>

      <main class="workspace" id="workspace">
        <div class="tree-pane" id="tree-pane" role="tree" aria-label="JAZ call tree" tabindex="0"></div>

        <div class="canvas-pane" id="canvas-pane" hidden>
          <svg id="graph-svg" class="graph-svg" role="img" aria-label="JAZ hierarchical call graph">
            <g id="viewport-group">
              <g id="edges-layer"></g>
              <g id="badges-layer"></g>
              <g id="nodes-layer"></g>
            </g>
          </svg>
          <div class="canvas-controls" role="group" aria-label="Zoom controls">
            <button type="button" class="icon-btn" id="btn-zoom-out" aria-label="Zoom out">-</button>
            <span class="zoom-readout" id="zoom-readout">100%</span>
            <button type="button" class="icon-btn" id="btn-zoom-in" aria-label="Zoom in">+</button>
            <button type="button" class="icon-btn" id="btn-zoom-fit" aria-label="Fit to view">Fit</button>
          </div>
          <div class="minimap" id="minimap" aria-hidden="true">
            <svg id="minimap-svg" viewBox="0 0 180 110"></svg>
          </div>
        </div>

        <div class="empty-state" id="empty-state">
          <div class="empty-title">No trace events yet</div>
          <div class="empty-copy">Run a JAZ notebook cell, invoke @jaz in Chat, or drop a .jsonl or ATIF .json trace file onto this panel.</div>
          <div class="empty-actions">
            <button type="button" class="btn btn-primary" id="btn-empty-new-repl">New Interactive REPL</button>
            <button type="button" class="btn" id="btn-empty-tutorial">Open Tutorial</button>
            <button type="button" class="btn" id="btn-empty-open">Open Trace File</button>
          </div>
        </div>

        <div class="drop-overlay" id="drop-overlay" hidden>
          <div class="drop-card">Drop a .jsonl or ATIF .json trace file to load it</div>
        </div>
      </main>

      <div id="live-status" class="sr-only" aria-live="polite"></div>
    </div>
  `;

  bindEvents();
}

function setMenuOpen(open: boolean): void {
  state.menuOpen = open;
  const menu = document.getElementById("overflow-menu");
  const trigger = document.getElementById("btn-more-menu");
  if (menu) {
    menu.hidden = !open;
  }
  if (trigger) {
    trigger.setAttribute("aria-expanded", open ? "true" : "false");
  }
}

function setStatusFilter(next: StatusFilter, jumpToFirst: boolean): void {
  state.statusFilter = next;
  state.matchCursor = -1;
  document.querySelectorAll<HTMLButtonElement>(".filter-group .seg-btn").forEach((el) => {
    const active = el.dataset.filter === next;
    el.classList.toggle("active", active);
    el.setAttribute("aria-pressed", active ? "true" : "false");
  });
  renderAll();
  if (jumpToFirst && isFilterActive() && currentTree.matchedIds.length > 0) {
    stepMatch(1);
  } else {
    announce(`Filter set to ${next}: ${currentTree.matchedIds.length} calls`);
  }
}

function setViewMode(mode: ViewMode): void {
  const selectedNodeId = state.selectedNodeId;
  if (selectedNodeId) {
    expandAncestors(selectedNodeId);
  }
  ensureSelectedNodeMatchesLayout();
  state.viewMode = mode;
  document.querySelectorAll<HTMLButtonElement>(".view-group .seg-btn").forEach((el) => {
    const active = el.dataset.view === mode;
    el.classList.toggle("active", active);
    el.setAttribute("aria-pressed", active ? "true" : "false");
  });
  renderAll();
  if (selectedNodeId && mode === "graph") {
    requestAnimationFrame(() => centerGraphOnNode(selectedNodeId, true, true));
  } else if (selectedNodeId && mode === "tree") {
    requestAnimationFrame(() => scrollTreeNodeIntoView(selectedNodeId));
  }
  announce(`Switched to ${mode} view`);
}

function ensureSelectedNodeMatchesLayout(): void {
  const nodeId = state.selectedNodeId;
  if (!nodeId || !isFilterActive()) {
    return;
  }
  const visible = computeTreeRows(
    state.graph,
    state.collapsedIds,
    state.statusFilter,
    state.searchQuery
  ).rows.some((row) => row.node.id === nodeId);
  if (visible) {
    return;
  }
  state.statusFilter = "all";
  state.searchQuery = "";
  state.matchCursor = -1;
  const searchInput = document.getElementById("search-input") as HTMLInputElement | null;
  if (searchInput) {
    searchInput.value = "";
  }
  setStatusFilter("all", false);
}

function selectNode(nodeId: string, revealInspector = false, scrollIntoView = false): void {
  if (!state.graph.nodes[nodeId]) {
    return;
  }
  expandAncestors(nodeId);
  state.selectedNodeId = nodeId;
  postToExtension({ type: "selectNode", nodeId, revealInspector });
  renderAll();

  if (scrollIntoView) {
    if (state.viewMode === "tree") {
      const rowEl = document.querySelector<HTMLElement>(`.tree-row[data-node-id="${CSS.escape(nodeId)}"]`);
      rowEl?.scrollIntoView({ block: "nearest" });
    } else {
      centerGraphOnNode(nodeId);
    }
  }
}

function expandAncestors(nodeId: string): void {
  let cursor = state.graph.nodes[nodeId]?.parentId;
  const guard = new Set<string>([nodeId]);
  while (cursor && !guard.has(cursor)) {
    guard.add(cursor);
    state.collapsedIds.delete(cursor);
    cursor = state.graph.nodes[cursor]?.parentId;
  }
}

function stepMatch(delta: 1 | -1): void {
  const matches = currentTree.matchedIds;
  if (!isFilterActive() || matches.length === 0) {
    return;
  }
  let nextIndex: number;
  if (state.matchCursor < 0) {
    nextIndex = delta > 0 ? 0 : matches.length - 1;
  } else {
    nextIndex = (state.matchCursor + delta + matches.length) % matches.length;
  }
  state.matchCursor = nextIndex;
  const targetId = matches[nextIndex]!;
  selectNode(targetId, false, true);
  const label = state.graph.nodes[targetId]?.label ?? targetId;
  announce(`Match ${nextIndex + 1} of ${matches.length}: ${label}`);
}

function jumpToNextError(): void {
  const errors = currentTree.errorNodeIds;
  if (errors.length === 0) {
    announce("No errors in current trace");
    return;
  }
  state.errorCursor = (state.errorCursor + 1) % errors.length;
  const targetId = errors[state.errorCursor]!;
  selectNode(targetId, false, true);
  const label = state.graph.nodes[targetId]?.label ?? targetId;
  announce(`Error ${state.errorCursor + 1} of ${errors.length}: ${label}`);
}

function moveTreeSelection(delta: 1 | -1): void {
  const rows = currentTree.rows;
  if (rows.length === 0) {
    return;
  }
  const currentIdx = rows.findIndex((r) => r.node.id === state.selectedNodeId);
  const nextIdx =
    currentIdx < 0
      ? delta > 0
        ? 0
        : rows.length - 1
      : clamp(currentIdx + delta, 0, rows.length - 1);
  const targetId = rows[nextIdx]!.node.id;
  selectNode(targetId, false, true);
}

function bindEvents(): void {
  const searchInput = document.getElementById("search-input") as HTMLInputElement | null;
  searchInput?.addEventListener("input", () => {
    state.searchQuery = searchInput.value;
    state.matchCursor = -1;
    renderAll();
    if (state.searchQuery.trim().length > 0) {
      announce(`${currentTree.matchedIds.length} matching calls`);
    }
  });

  document.querySelectorAll<HTMLButtonElement>(".filter-group .seg-btn").forEach((btn) => {
    btn.addEventListener("click", () => {
      const next = (btn.dataset.filter ?? "all") as StatusFilter;
      setStatusFilter(next, next !== "all");
    });
  });

  document.querySelectorAll<HTMLButtonElement>(".view-group .seg-btn").forEach((btn) => {
    btn.addEventListener("click", () => {
      const next = (btn.dataset.view ?? "tree") as ViewMode;
      setViewMode(next);
    });
  });

  document.getElementById("btn-prev-match")?.addEventListener("click", () => stepMatch(-1));
  document.getElementById("btn-next-match")?.addEventListener("click", () => stepMatch(1));

  document.getElementById("btn-more-menu")?.addEventListener("click", (e) => {
    e.stopPropagation();
    setMenuOpen(!state.menuOpen);
  });

  document.addEventListener("click", (e) => {
    if (!state.menuOpen) {
      return;
    }
    const target = e.target as Element | null;
    if (!target?.closest(".menu-wrap")) {
      setMenuOpen(false);
    }
  });

  document.getElementById("menu-collapse-healthy")?.addEventListener("click", () => {
    setMenuOpen(false);
    state.collapsedIds = computeHealthyCollapsibleIds(state.graph);
    renderAll();
    if (state.viewMode === "graph") {
      fitToViewport();
    }
    announce("Collapsed healthy subtrees");
  });

  document.getElementById("menu-expand-all")?.addEventListener("click", () => {
    setMenuOpen(false);
    state.collapsedIds.clear();
    renderAll();
    if (state.viewMode === "graph") {
      fitToViewport();
    }
    announce("Expanded all subtrees");
  });

  document.getElementById("menu-collapse-all")?.addEventListener("click", () => {
    setMenuOpen(false);
    state.collapsedIds.clear();
    for (const node of Object.values(state.graph.nodes)) {
      if (node.childIds.length > 0 && node.parentId) {
        state.collapsedIds.add(node.id);
      }
    }
    if (state.collapsedIds.size === 0) {
      for (const rootId of state.graph.rootIds) {
        if ((state.graph.nodes[rootId]?.childIds.length ?? 0) > 0) {
          state.collapsedIds.add(rootId);
        }
      }
    }
    renderAll();
    if (state.viewMode === "graph") {
      fitToViewport();
    }
    announce("Collapsed subtrees");
  });

  document.getElementById("menu-open-trace")?.addEventListener("click", () => {
    setMenuOpen(false);
    postToExtension({ type: "openTrace" });
  });

  document.getElementById("menu-export-trace")?.addEventListener("click", () => {
    setMenuOpen(false);
    postToExtension({ type: "exportTrace" });
  });

  document.getElementById("menu-live-session")?.addEventListener("click", () => {
    setMenuOpen(false);
    postToExtension({ type: "liveSession" });
  });

  document.getElementById("menu-clear")?.addEventListener("click", () => {
    setMenuOpen(false);
    state.collapsedIds.clear();
    state.selectedNodeId = undefined;
    state.matchCursor = -1;
    state.errorCursor = -1;
    state.hasAutoFit = false;
    state.graph = createEmptyCallGraphState("Live Session");
    postToExtension({ type: "clearTrace" });
    renderAll();
    announce("Cleared call graph");
  });

  document.getElementById("btn-empty-new-repl")?.addEventListener("click", () => {
    postToExtension({ type: "newRepl" });
  });
  document.getElementById("btn-empty-tutorial")?.addEventListener("click", () => {
    postToExtension({ type: "openTutorial" });
  });
  document.getElementById("btn-empty-open")?.addEventListener("click", () => {
    postToExtension({ type: "openTrace" });
  });

  document.getElementById("btn-zoom-fit")?.addEventListener("click", () => fitToViewport());
  document.getElementById("btn-zoom-in")?.addEventListener("click", () => adjustZoom(1.2));
  document.getElementById("btn-zoom-out")?.addEventListener("click", () => adjustZoom(1 / 1.2));

  bindCanvasPanZoom();
  bindDragAndDrop();
  bindKeyboardShortcuts();

  window.addEventListener("resize", () => {
    if (state.viewMode === "graph" && state.graph.summary.totalNodes > 0) {
      renderMinimap();
    }
  });
}

function bindCanvasPanZoom(): void {
  const canvasPane = document.getElementById("canvas-pane");
  const svg = document.getElementById("graph-svg");
  if (!canvasPane || !svg) {
    return;
  }

  svg.addEventListener(
    "wheel",
    (e) => {
      e.preventDefault();
      const rect = svg.getBoundingClientRect();
      const mouseX = e.clientX - rect.left;
      const mouseY = e.clientY - rect.top;
      const factor = e.deltaY < 0 ? 1.12 : 1 / 1.12;
      const nextZoom = clamp(state.zoom * factor, 0.2, 2.5);
      const ratio = nextZoom / state.zoom;
      state.panX = mouseX - (mouseX - state.panX) * ratio;
      state.panY = mouseY - (mouseY - state.panY) * ratio;
      state.zoom = nextZoom;
      applyViewportTransform();
    },
    { passive: false }
  );

  svg.addEventListener("pointerdown", (e) => {
    const target = e.target as Element | null;
    if (target?.closest(".node-group") || target?.closest(".collapse-btn")) {
      return;
    }
    isPanning = true;
    panOriginX = e.clientX;
    panOriginY = e.clientY;
    panStartX = state.panX;
    panStartY = state.panY;
    canvasPane.classList.add("panning");
    svg.setPointerCapture(e.pointerId);
  });

  svg.addEventListener("pointermove", (e) => {
    if (!isPanning) {
      return;
    }
    state.panX = panStartX + (e.clientX - panOriginX);
    state.panY = panStartY + (e.clientY - panOriginY);
    applyViewportTransform();
  });

  const endPan = (): void => {
    isPanning = false;
    canvasPane.classList.remove("panning");
  };
  svg.addEventListener("pointerup", endPan);
  svg.addEventListener("pointercancel", endPan);
}

function bindDragAndDrop(): void {
  const workspace = document.getElementById("workspace");
  const overlay = document.getElementById("drop-overlay");
  if (!workspace || !overlay) {
    return;
  }

  workspace.addEventListener("dragenter", (e) => {
    e.preventDefault();
    dragDepth += 1;
    overlay.hidden = false;
  });

  workspace.addEventListener("dragover", (e) => {
    e.preventDefault();
    if (e.dataTransfer) {
      e.dataTransfer.dropEffect = "copy";
    }
  });

  workspace.addEventListener("dragleave", (e) => {
    e.preventDefault();
    dragDepth = Math.max(0, dragDepth - 1);
    if (dragDepth === 0) {
      overlay.hidden = true;
    }
  });

  workspace.addEventListener("drop", (e) => {
    e.preventDefault();
    dragDepth = 0;
    overlay.hidden = true;
    const files = e.dataTransfer?.files;
    if (!files || files.length === 0) {
      return;
    }
    const traceFile = Array.from(files).find(
      (f) => f.name.toLowerCase().endsWith(".jsonl") || f.name.toLowerCase().endsWith(".json")
    );
    if (!traceFile) {
      announce("Drop a .jsonl or ATIF .json file");
      return;
    }
    void traceFile.text().then((content) => {
      postToExtension({
        type: "dropTraceContent",
        fileName: traceFile.name,
        content
      });
      announce(`Loading trace file ${traceFile.name}`);
    });
  });
}

function bindKeyboardShortcuts(): void {
  window.addEventListener("keydown", (e) => {
    const target = e.target as HTMLElement | null;
    const inInput =
      target?.tagName === "INPUT" ||
      target?.tagName === "TEXTAREA" ||
      Boolean(target?.isContentEditable);

    if (e.key === "Escape") {
      if (state.menuOpen) {
        setMenuOpen(false);
        return;
      }
      const searchInput = document.getElementById("search-input") as HTMLInputElement | null;
      if (inInput && searchInput) {
        searchInput.blur();
      }
      if (state.searchQuery.length > 0 || state.statusFilter !== "all") {
        state.searchQuery = "";
        if (searchInput) {
          searchInput.value = "";
        }
        setStatusFilter("all", false);
      }
      return;
    }

    if (inInput) {
      if (e.key === "Enter" && currentTree.matchedIds.length > 0) {
        e.preventDefault();
        stepMatch(1);
      }
      return;
    }

    if (e.ctrlKey || e.metaKey || e.altKey || e.isComposing) {
      return;
    }

    const key = e.key.toLowerCase();
    if (key === "t") {
      e.preventDefault();
      setViewMode("tree");
      return;
    }
    if (key === "g") {
      e.preventDefault();
      setViewMode("graph");
      return;
    }
    if (key === "v") {
      e.preventDefault();
      setViewMode(state.viewMode === "tree" ? "graph" : "tree");
      return;
    }

    if (e.key === "/") {
      e.preventDefault();
      const searchInput = document.getElementById("search-input") as HTMLInputElement | null;
      searchInput?.focus();
      searchInput?.select();
      return;
    }

    if (e.key === "j" || e.key === "ArrowDown") {
      e.preventDefault();
      moveTreeSelection(1);
      return;
    }

    if (e.key === "k" || e.key === "ArrowUp") {
      e.preventDefault();
      moveTreeSelection(-1);
      return;
    }

    if (e.key === "e") {
      e.preventDefault();
      jumpToNextError();
      return;
    }

    if (e.key === "Enter" && state.selectedNodeId) {
      e.preventDefault();
      selectNode(state.selectedNodeId, true, false);
      return;
    }

    if (e.key === "ArrowLeft" && state.viewMode === "tree" && state.selectedNodeId) {
      const node = state.graph.nodes[state.selectedNodeId];
      if (!node) {
        return;
      }
      if (node.childIds.length > 0 && !state.collapsedIds.has(node.id)) {
        e.preventDefault();
        state.collapsedIds.add(node.id);
        renderAll();
      } else if (node.parentId) {
        e.preventDefault();
        selectNode(node.parentId, false, true);
      }
      return;
    }

    if (e.key === "ArrowRight" && state.viewMode === "tree" && state.selectedNodeId) {
      const node = state.graph.nodes[state.selectedNodeId];
      if (!node) {
        return;
      }
      if (state.collapsedIds.has(node.id)) {
        e.preventDefault();
        state.collapsedIds.delete(node.id);
        renderAll();
      } else if (node.childIds.length > 0) {
        e.preventDefault();
        selectNode(node.childIds[0]!, false, true);
      }
    }
  });
}

function adjustZoom(factor: number): void {
  const svg = document.getElementById("graph-svg");
  if (!svg) {
    return;
  }
  const rect = svg.getBoundingClientRect();
  const cx = rect.width / 2;
  const cy = rect.height / 2;
  const nextZoom = clamp(state.zoom * factor, 0.2, 2.5);
  const ratio = nextZoom / state.zoom;
  state.panX = cx - (cx - state.panX) * ratio;
  state.panY = cy - (cy - state.panY) * ratio;
  state.zoom = nextZoom;
  applyViewportTransform();
}

function fitToViewport(): void {
  const svg = document.getElementById("graph-svg");
  if (!svg || currentLayout.nodes.length === 0) {
    return;
  }
  const rect = svg.getBoundingClientRect();
  if (rect.width <= 0 || rect.height <= 0) {
    return;
  }
  const pad = 24;
  const scaleX = (rect.width - pad * 2) / currentLayout.width;
  const scaleY = (rect.height - pad * 2) / currentLayout.height;
  const zoom = clamp(Math.min(scaleX, scaleY, 1.05), 0.18, 1.25);
  state.zoom = zoom;
  state.panX = (rect.width - currentLayout.width * zoom) / 2;
  state.panY = Math.max(pad, (rect.height - currentLayout.height * zoom) / 2);
  applyViewportTransform();
}

function centerGraphOnNode(nodeId: string, smooth = false, zoomToFocus = false): void {
  const positioned = currentLayout.nodes.find((n) => n.node.id === nodeId);
  const svg = document.getElementById("graph-svg");
  if (positioned && svg) {
    const rect = svg.getBoundingClientRect();
    if (zoomToFocus) {
      const focusScale = Math.min(
        1.1,
        (rect.width - 48) / (positioned.width * 2.4),
        (rect.height - 48) / (positioned.height * 3.6)
      );
      state.zoom = clamp(focusScale, 0.78, 1.1);
    }
    state.panX = rect.width / 2 - (positioned.x + positioned.width / 2) * state.zoom;
    state.panY = rect.height / 2 - (positioned.y + positioned.height / 2) * state.zoom;
    applyViewportTransform(smooth);
  }
}

function focusNode(nodeId: string): void {
  if (!state.graph.nodes[nodeId]) {
    return;
  }
  selectNode(nodeId, false, true);
}

function applyViewportTransform(smooth = false): void {
  const group = document.getElementById("viewport-group");
  if (group) {
    if (smooth) {
      group.classList.add("is-focus-transition");
      window.setTimeout(() => group.classList.remove("is-focus-transition"), 220);
    }
    group.setAttribute(
      "transform",
      `translate(${state.panX.toFixed(1)}, ${state.panY.toFixed(1)}) scale(${state.zoom.toFixed(3)})`
    );
  }
  const readout = document.getElementById("zoom-readout");
  if (readout) {
    readout.textContent = `${Math.round(state.zoom * 100)}%`;
  }
  renderMinimap();
}

function scrollTreeNodeIntoView(nodeId: string): void {
  const row = document.querySelector<HTMLElement>(
    `.tree-row[data-node-id="${CSS.escape(nodeId)}"]`
  );
  row?.scrollIntoView({ block: "center" });
}

function updateToolbarControls(): void {
  const isEmpty = state.graph.summary.totalNodes === 0;
  const errBtn = document.getElementById("btn-filter-errors") as HTMLButtonElement | null;
  const retBtn = document.getElementById("btn-filter-retries") as HTMLButtonElement | null;
  const prevBtn = document.getElementById("btn-prev-match") as HTMLButtonElement | null;
  const nextBtn = document.getElementById("btn-next-match") as HTMLButtonElement | null;

  const errCount = currentTree.errorNodeIds.length;
  const retCount = currentTree.retryNodeIds.length;
  if (errBtn) {
    errBtn.textContent = `Err ${errCount}`;
    errBtn.classList.toggle("has-count", errCount > 0);
  }
  if (retBtn) {
    retBtn.textContent = `Ret ${retCount}`;
    retBtn.classList.toggle("has-count", retCount > 0);
  }

  const canStep = !isEmpty && isFilterActive() && currentTree.matchedIds.length > 0;
  if (prevBtn) {
    prevBtn.disabled = !canStep;
  }
  if (nextBtn) {
    nextBtn.disabled = !canStep;
  }

  for (const id of [
    "menu-collapse-healthy",
    "menu-expand-all",
    "menu-collapse-all",
    "menu-export-trace",
    "menu-clear"
  ]) {
    const btn = document.getElementById(id) as HTMLButtonElement | null;
    if (btn) {
      btn.disabled = isEmpty;
      btn.setAttribute("aria-disabled", isEmpty ? "true" : "false");
    }
  }
}

function renderSummary(): void {
  const strip = document.getElementById("summary-strip");
  if (!strip) {
    return;
  }
  const s = state.graph.summary;
  const totalTok = s.totalPromptTokens + s.totalCompletionTokens;
  const filteredNote = isFilterActive()
    ? `<span class="metric-chip">${currentTree.matchedIds.length} matched</span>`
    : "";

  strip.innerHTML = `
    <div class="summary-metrics">
      <div class="metric"><span class="metric-label">Calls</span><span class="metric-val">${s.totalNodes}</span></div>
      <div class="metric"><span class="metric-label">Depth</span><span class="metric-val">${s.maxDepth}</span></div>
      <div class="metric"><span class="metric-label">Steps</span><span class="metric-val">${s.totalSteps}</span></div>
      <div class="metric"><span class="metric-label">Tokens</span><span class="metric-val">${totalTok.toLocaleString()}</span></div>
      <div class="metric"><span class="metric-label">Cost</span><span class="metric-val">${formatCost(s.totalCostUsd)}</span></div>
      <div class="metric"><span class="metric-label">Elapsed</span><span class="metric-val">${formatDuration(s.totalDurationMs)}</span></div>
      ${filteredNote}
    </div>
    <div class="summary-source" title="${escapeHtml(s.sourceLabel)}">${escapeHtml(s.sourceLabel)}</div>
  `;
}

function renderTree(): void {
  const treePane = document.getElementById("tree-pane");
  if (!treePane) {
    return;
  }
  const isEmpty = state.graph.summary.totalNodes === 0;
  treePane.hidden = isEmpty || state.viewMode !== "tree";
  if (treePane.hidden) {
    return;
  }

  if (currentTree.rows.length === 0) {
    treePane.innerHTML = `<div class="tree-no-matches">No calls match the active filter.</div>`;
    return;
  }

  treePane.innerHTML = currentTree.rows.map((row) => renderTreeRow(row)).join("");

  treePane.querySelectorAll<HTMLElement>(".tree-row").forEach((el) => {
    const id = el.dataset.nodeId;
    if (!id) {
      return;
    }
    el.addEventListener("click", (e) => {
      if ((e.target as Element | null)?.closest(".row-chevron")) {
        return;
      }
      selectNode(id, false, false);
    });
    el.addEventListener("dblclick", (e) => {
      if ((e.target as Element | null)?.closest(".row-chevron")) {
        return;
      }
      selectNode(id, true, false);
    });
  });

  treePane.querySelectorAll<HTMLButtonElement>(".row-chevron").forEach((btn) => {
    const id = btn.dataset.toggleId;
    if (!id) {
      return;
    }
    btn.addEventListener("click", (e) => {
      e.stopPropagation();
      if (state.collapsedIds.has(id)) {
        state.collapsedIds.delete(id);
      } else {
        state.collapsedIds.add(id);
      }
      renderAll();
    });
  });
}

function renderTreeRow(row: TreeRow): string {
  const { node, depthIndex, hasChildren, isCollapsed, hiddenDescendantCount, descendantErrorCount, gatherChildCount, matchesFilter, barStartPct, barWidthPct } = row;
  const selected = state.selectedNodeId === node.id;
  const stClass = statusClass(node.status);

  const guides = Array.from({ length: depthIndex }, (_, i) =>
    `<span class="indent-guide" style="left:${i * 18 + 8}px"></span>`
  ).join("");

  const chevronHtml = hasChildren
    ? `<button type="button" class="row-chevron" data-toggle-id="${escapeHtml(node.id)}" aria-label="${isCollapsed ? "Expand" : "Collapse"} ${escapeHtml(node.label)}" aria-expanded="${isCollapsed ? "false" : "true"}">${isCollapsed ? "▸" : "▾"}</button>`
    : `<span class="row-chevron-spacer" aria-hidden="true"></span>`;

  const metricsText =
    node.kind === "repl_user"
      ? formatDuration(node.durationMs)
      : `${formatTokens(node.promptTokens, node.completionTokens)} · ${formatDuration(node.durationMs)}`;

  const collapsedBadge =
    isCollapsed && hiddenDescendantCount > 0
      ? `<span class="row-pill pill-collapsed">+${hiddenDescendantCount}</span>`
      : "";
  const gatherBadge =
    gatherChildCount >= 2
      ? `<span class="row-pill pill-gather">gather ×${gatherChildCount}</span>`
      : "";
  const retryBadge =
    node.retryCount > 0 ? `<span class="row-pill pill-retry">${node.retryCount}R</span>` : "";
  const errorBadge =
    node.errorCount > 0 ? `<span class="row-pill pill-error">${node.errorCount}E</span>` : "";
  const childErrBadge =
    descendantErrorCount > 0
      ? `<span class="row-pill pill-child-err">!${descendantErrorCount} child</span>`
      : "";

  return `
    <div class="tree-row ${stClass}${selected ? " is-selected" : ""}${matchesFilter ? "" : " is-dimmed"}"
         role="treeitem"
         aria-selected="${selected ? "true" : "false"}"
         aria-level="${depthIndex + 1}"
         data-node-id="${escapeHtml(node.id)}"
         data-match="${matchesFilter ? "true" : "false"}"
         data-status="${escapeHtml(node.status)}">
      <div class="row-indent" style="width:${depthIndex * 18}px" aria-hidden="true">${guides}</div>
      ${chevronHtml}
      <span class="row-dot ${stClass}" aria-hidden="true"></span>
      <span class="row-label" title="${escapeHtml(node.label)}">${escapeHtml(node.label)}</span>
      <div class="row-right">
        ${collapsedBadge}
        ${gatherBadge}
        <span class="row-metrics mono">${escapeHtml(metricsText)}</span>
        ${retryBadge}
        ${errorBadge}
        ${childErrBadge}
      </div>
      <span class="row-hairline ${stClass}" style="left:${barStartPct.toFixed(2)}%;width:${barWidthPct.toFixed(2)}%" aria-hidden="true"></span>
    </div>
  `;
}

function renderGraph(): void {
  const canvasPane = document.getElementById("canvas-pane");
  const edgesLayer = document.getElementById("edges-layer");
  const badgesLayer = document.getElementById("badges-layer");
  const nodesLayer = document.getElementById("nodes-layer");
  const minimap = document.getElementById("minimap");
  if (!canvasPane || !edgesLayer || !badgesLayer || !nodesLayer || !minimap) {
    return;
  }

  const isEmpty = state.graph.summary.totalNodes === 0;
  canvasPane.hidden = isEmpty || state.viewMode !== "graph";
  minimap.style.display = !canvasPane.hidden && currentLayout.nodes.length > 0 ? "block" : "none";

  if (canvasPane.hidden) {
    return;
  }

  edgesLayer.innerHTML = currentLayout.edges
    .map((e) => {
      const cls = e.isParallel ? "edge-path edge-parallel" : "edge-path";
      return `<path class="${cls}" data-edge-id="${escapeHtml(e.edge.id)}" d="${e.path}" />`;
    })
    .join("");

  badgesLayer.innerHTML = currentLayout.parallelBadges
    .map((b) => {
      const text = `gather ×${b.count}`;
      const w = Math.max(66, text.length * 6.5 + 14);
      return `
        <g class="parallel-badge" transform="translate(${(b.x - w / 2).toFixed(1)}, ${(b.y - 10).toFixed(1)})">
          <rect width="${w.toFixed(1)}" height="20" rx="10" />
          <text x="${(w / 2).toFixed(1)}" y="13.5" text-anchor="middle">${escapeHtml(text)}</text>
        </g>
      `;
    })
    .join("");

  nodesLayer.innerHTML = currentLayout.nodes
    .map((pn) => renderSvgNode(pn, currentLayout.maxDurationMs))
    .join("");

  nodesLayer.querySelectorAll<SVGGElement>(".node-group").forEach((el) => {
    const id = el.dataset.nodeId;
    if (!id) {
      return;
    }
    el.addEventListener("click", (e) => {
      if ((e.target as Element | null)?.closest(".collapse-btn")) {
        return;
      }
      selectNode(id, false, false);
    });
    el.addEventListener("dblclick", (e) => {
      if ((e.target as Element | null)?.closest(".collapse-btn")) {
        return;
      }
      selectNode(id, true, false);
    });
  });

  nodesLayer.querySelectorAll<SVGGElement>(".collapse-btn").forEach((btn) => {
    const id = btn.dataset.toggleId;
    if (!id) {
      return;
    }
    btn.addEventListener("click", (e) => {
      e.stopPropagation();
      if (state.collapsedIds.has(id)) {
        state.collapsedIds.delete(id);
      } else {
        state.collapsedIds.add(id);
      }
      renderAll();
    });
  });

  applyViewportTransform();
}

function renderSvgNode(pn: PositionedNode, maxDurationMs: number): string {
  const { node, x, y, width, height, isCollapsed, hiddenDescendantCount, matchesFilter } = pn;
  const selected = state.selectedNodeId === node.id;
  const stClass = statusClass(node.status);
  const ratio = clamp((node.durationMs || 0) / Math.max(1, maxDurationMs), 0.04, 1);
  const barWidth = Math.round((width - 24) * ratio);
  const title = truncateText(node.label, 31);
  const alertBits: string[] = [];
  if (node.retryCount > 0) {
    alertBits.push(`${node.retryCount}R`);
  }
  if (node.errorCount > 0) {
    alertBits.push(`${node.errorCount}E`);
  }

  const subtitleParts: string[] = [];
  if (node.kind === "repl_user") {
    subtitleParts.push("C# REPL");
  } else {
    subtitleParts.push(`d${node.depth}`);
    subtitleParts.push(`${node.steps.length} step${node.steps.length === 1 ? "" : "s"}`);
    if (node.model) {
      subtitleParts.push(node.model);
    }
  }
  const subtitleMaxChars = alertBits.length > 0 ? 25 : 34;
  const subtitle = truncateText(subtitleParts.join(" · "), subtitleMaxChars);
  const metaRight =
    node.kind === "repl_user"
      ? formatDuration(node.durationMs)
      : `${formatTokens(node.promptTokens, node.completionTokens)} · ${formatDuration(node.durationMs)}`;

  const hasChildren = node.childIds.length > 0;
  const collapseLabel = isCollapsed ? `+${hiddenDescendantCount}` : "-";
  const focusRing = selected
    ? `<rect class="node-focus-ring" x="-5" y="-5" width="${width + 10}" height="${height + 10}" rx="10" />`
    : "";

  return `
    <g class="node-group ${stClass}${selected ? " is-selected" : ""}${matchesFilter ? "" : " is-dimmed"}"
       data-node-id="${escapeHtml(node.id)}"
       data-match="${matchesFilter ? "true" : "false"}"
       data-status="${escapeHtml(node.status)}"
       transform="translate(${x.toFixed(1)}, ${y.toFixed(1)})">
      ${focusRing}
      <rect class="node-card" width="${width}" height="${height}" rx="6" />
      <rect class="node-accent" x="0" y="0" width="4" height="${height}" rx="2" />
      <circle class="status-dot" cx="17" cy="21" r="4" />
      ${node.status === "running" ? `<circle class="status-pulse" cx="17" cy="21" r="7" />` : ""}
      <text class="node-title" x="28" y="25">${escapeHtml(title)}</text>
      <text class="node-subtitle" x="14" y="44">${escapeHtml(subtitle)}</text>
      ${alertBits.length > 0 ? `<text class="node-alerts" x="${width - 12}" y="44" text-anchor="end">${escapeHtml(alertBits.join(" "))}</text>` : ""}
      <rect class="timeline-fill" x="12" y="56" width="${barWidth}" height="2" rx="1" />
      <text class="node-meta" x="12" y="75">${escapeHtml(node.returnType ? `-> ${node.returnType}` : node.status)}</text>
      <text class="node-meta node-meta-right" x="${width - 12}" y="75" text-anchor="end">${escapeHtml(metaRight)}</text>
      ${
        hasChildren
          ? `<g class="collapse-btn" data-toggle-id="${escapeHtml(node.id)}" transform="translate(${(width / 2 - 16).toFixed(1)}, ${height - 10})">
               <rect width="32" height="20" rx="10" />
               <text x="16" y="13.5" text-anchor="middle">${escapeHtml(collapseLabel)}</text>
             </g>`
          : ""
      }
    </g>
  `;
}

function renderMinimap(): void {
  const mini = document.getElementById("minimap-svg");
  const mainSvg = document.getElementById("graph-svg");
  if (!mini || !mainSvg || currentLayout.nodes.length === 0) {
    return;
  }
  const mw = 180;
  const mh = 110;
  const scale = Math.min((mw - 12) / currentLayout.width, (mh - 12) / currentLayout.height);
  const ox = (mw - currentLayout.width * scale) / 2;
  const oy = (mh - currentLayout.height * scale) / 2;

  const rects = currentLayout.nodes
    .map((pn) => {
      const rx = ox + pn.x * scale;
      const ry = oy + pn.y * scale;
      const rw = Math.max(2.5, pn.width * scale);
      const rh = Math.max(2, pn.height * scale);
      const cls = `mini-node ${statusClass(pn.node.status)}${state.selectedNodeId === pn.node.id ? " is-selected" : ""}`;
      return `<rect class="${cls}" x="${rx.toFixed(1)}" y="${ry.toFixed(1)}" width="${rw.toFixed(1)}" height="${rh.toFixed(1)}" rx="1" />`;
    })
    .join("");

  const viewRect = mainSvg.getBoundingClientRect();
  const vx = ox + (-state.panX / state.zoom) * scale;
  const vy = oy + (-state.panY / state.zoom) * scale;
  const vw = (viewRect.width / state.zoom) * scale;
  const vh = (viewRect.height / state.zoom) * scale;

  mini.innerHTML = `${rects}<rect class="mini-viewport" x="${vx.toFixed(1)}" y="${vy.toFixed(1)}" width="${Math.max(8, vw).toFixed(1)}" height="${Math.max(8, vh).toFixed(1)}" />`;
}

function renderAll(): void {
  currentTree = computeTreeRows(
    state.graph,
    state.collapsedIds,
    state.statusFilter,
    state.searchQuery
  );
  currentLayout = computeGraphLayout(
    state.graph,
    state.collapsedIds,
    state.statusFilter,
    state.searchQuery
  );

  const emptyState = document.getElementById("empty-state");
  if (emptyState) {
    emptyState.style.display = state.graph.summary.totalNodes === 0 ? "flex" : "none";
  }

  updateToolbarControls();
  renderSummary();
  renderTree();
  renderGraph();
}

window.addEventListener("message", (event: MessageEvent<ExtensionToWebviewMessage>) => {
  const msg = event.data;
  if (!msg || typeof msg !== "object") {
    return;
  }
  if (msg.type === "state") {
    const prevCount = state.graph.summary.totalNodes;
    state.graph = msg.state;
    if (msg.selectedNodeId !== undefined) {
      state.selectedNodeId = msg.selectedNodeId;
    } else if (state.selectedNodeId && !state.graph.nodes[state.selectedNodeId]) {
      state.selectedNodeId = state.graph.selectedNodeId;
    } else if (!state.selectedNodeId && state.graph.selectedNodeId) {
      state.selectedNodeId = state.graph.selectedNodeId;
    }
    renderAll();
    if (state.viewMode === "graph") {
      if (!state.hasAutoFit && state.graph.summary.totalNodes > 0) {
        state.hasAutoFit = true;
        fitToViewport();
      } else if (prevCount === 0 && state.graph.summary.totalNodes > 0) {
        fitToViewport();
      }
    }
  } else if (msg.type === "focusNode") {
    focusNode(msg.nodeId);
  } else if (msg.type === "selectNode") {
    if (msg.nodeId && state.graph.nodes[msg.nodeId]) {
      expandAncestors(msg.nodeId);
      state.selectedNodeId = msg.nodeId;
      renderAll();
      if (state.viewMode === "tree") {
        requestAnimationFrame(() => scrollTreeNodeIntoView(msg.nodeId!));
      } else {
        requestAnimationFrame(() => centerGraphOnNode(msg.nodeId!, true, true));
      }
    } else if (msg.nodeId === undefined) {
      state.selectedNodeId = undefined;
      renderAll();
    }
  }
});

mountShell();
renderAll();
postToExtension({ type: "ready" });
