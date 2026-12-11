import type { CallGraphEdge, CallGraphNode, CallGraphState } from "../protocol/types.js";
import { isNodeError } from "./shared.js";

export const NODE_WIDTH = 268;
export const NODE_HEIGHT = 88;
export const H_GAP = 28;
export const V_GAP = 78;
export const ROOT_GAP = 48;
export const MARGIN_X = 40;
export const MARGIN_Y = 36;

export type StatusFilter = "all" | "errors" | "retries";

export interface TreeRow {
  readonly node: CallGraphNode;
  readonly depthIndex: number;
  readonly hasChildren: boolean;
  readonly isCollapsed: boolean;
  readonly hiddenDescendantCount: number;
  readonly descendantErrorCount: number;
  readonly gatherChildCount: number;
  readonly matchesFilter: boolean;
  readonly barStartPct: number;
  readonly barWidthPct: number;
}

export interface TreeLayout {
  readonly rows: readonly TreeRow[];
  readonly matchedIds: readonly string[];
  readonly errorNodeIds: readonly string[];
  readonly retryNodeIds: readonly string[];
  readonly maxDurationMs: number;
}

export interface PositionedNode {
  readonly node: CallGraphNode;
  readonly x: number;
  readonly y: number;
  readonly width: number;
  readonly height: number;
  readonly hiddenDescendantCount: number;
  readonly isCollapsed: boolean;
  readonly matchesFilter: boolean;
}

export interface PositionedEdge {
  readonly edge: CallGraphEdge;
  readonly fromX: number;
  readonly fromY: number;
  readonly toX: number;
  readonly toY: number;
  readonly path: string;
  readonly isParallel: boolean;
}

export interface ParallelBadge {
  readonly key: string;
  readonly x: number;
  readonly y: number;
  readonly count: number;
  readonly iteration?: number;
}

export interface GraphLayout {
  readonly nodes: readonly PositionedNode[];
  readonly edges: readonly PositionedEdge[];
  readonly parallelBadges: readonly ParallelBadge[];
  readonly width: number;
  readonly height: number;
  readonly matchedCount: number;
  readonly maxDurationMs: number;
}

export function nodeMatchesFilter(
  node: CallGraphNode,
  statusFilter: StatusFilter,
  query: string
): boolean {
  if (statusFilter === "errors") {
    const hasErr =
      node.errorCount > 0 ||
      node.status === "failed" ||
      node.status === "raised" ||
      node.status === "aborted" ||
      Boolean(node.exception);
    if (!hasErr) {
      return false;
    }
  } else if (statusFilter === "retries") {
    if (node.retryCount === 0) {
      return false;
    }
  }

  const trimmed = query.trim().toLowerCase();
  if (trimmed.length === 0) {
    return true;
  }

  const haystack = [
    node.id,
    node.label,
    node.prompt ?? "",
    node.model ?? "",
    node.target ?? "",
    node.returnValue ?? "",
    node.exception ?? "",
    node.code ?? "",
    node.stdout ?? "",
    ...node.steps.map((s) => `${s.code ?? ""} ${s.stdout ?? ""} ${s.replException ?? ""} ${s.llmException ?? ""}`)
  ]
    .join(" ")
    .toLowerCase();

  return haystack.includes(trimmed);
}

export function computeGraphLayout(
  state: CallGraphState,
  collapsedIds: ReadonlySet<string>,
  statusFilter: StatusFilter,
  searchQuery: string
): GraphLayout {
  const filterActive = statusFilter !== "all" || searchQuery.trim().length > 0;
  const directMatches = new Set<string>();
  const includedIds = new Set<string>();

  for (const node of Object.values(state.nodes)) {
    if (nodeMatchesFilter(node, statusFilter, searchQuery)) {
      directMatches.add(node.id);
      includedIds.add(node.id);
      let cursor = node.parentId;
      const guard = new Set<string>([node.id]);
      while (cursor && state.nodes[cursor] && !guard.has(cursor)) {
        guard.add(cursor);
        includedIds.add(cursor);
        cursor = state.nodes[cursor]!.parentId;
      }
    }
  }

  const visibleChildrenMap = new Map<string, string[]>();
  const hiddenCountMap = new Map<string, number>();

  const countDescendants = (id: string, guard: Set<string>): number => {
    const node = state.nodes[id];
    if (!node) {
      return 0;
    }
    let total = 0;
    for (const childId of node.childIds) {
      if (!includedIds.has(childId) || guard.has(childId)) {
        continue;
      }
      guard.add(childId);
      total += 1 + countDescendants(childId, guard);
    }
    return total;
  };

  for (const id of includedIds) {
    const node = state.nodes[id]!;
    const includedChildren = node.childIds.filter((cid) => includedIds.has(cid));
    if (collapsedIds.has(id)) {
      visibleChildrenMap.set(id, []);
      hiddenCountMap.set(id, countDescendants(id, new Set<string>([id])));
    } else {
      visibleChildrenMap.set(id, includedChildren);
      hiddenCountMap.set(id, 0);
    }
  }

  const subtreeWidth = new Map<string, number>();
  const measure = (id: string, guard: Set<string>): number => {
    const cached = subtreeWidth.get(id);
    if (cached !== undefined) {
      return cached;
    }
    const kids = (visibleChildrenMap.get(id) ?? []).filter((cid) => !guard.has(cid));
    if (kids.length === 0) {
      subtreeWidth.set(id, NODE_WIDTH);
      return NODE_WIDTH;
    }
    let sum = 0;
    for (let i = 0; i < kids.length; i++) {
      const cid = kids[i]!;
      guard.add(cid);
      sum += measure(cid, guard);
      if (i > 0) {
        sum += H_GAP;
      }
    }
    const width = Math.max(NODE_WIDTH, sum);
    subtreeWidth.set(id, width);
    return width;
  };

  const visibleRoots = state.rootIds.filter((id) => includedIds.has(id));
  for (const rootId of visibleRoots) {
    measure(rootId, new Set<string>([rootId]));
  }

  const positionedById = new Map<string, PositionedNode>();
  const positionedList: PositionedNode[] = [];
  let maxX = MARGIN_X + NODE_WIDTH;
  let maxY = MARGIN_Y + NODE_HEIGHT;
  let maxDurationMs = 1;

  const place = (id: string, left: number, layer: number, guard: Set<string>): void => {
    const node = state.nodes[id];
    if (!node) {
      return;
    }
    const width = subtreeWidth.get(id) ?? NODE_WIDTH;
    const x = left + (width - NODE_WIDTH) / 2;
    const y = MARGIN_Y + layer * (NODE_HEIGHT + V_GAP);
    maxX = Math.max(maxX, x + NODE_WIDTH);
    maxY = Math.max(maxY, y + NODE_HEIGHT);
    maxDurationMs = Math.max(maxDurationMs, node.durationMs || 1);

    const pos: PositionedNode = {
      node,
      x,
      y,
      width: NODE_WIDTH,
      height: NODE_HEIGHT,
      hiddenDescendantCount: hiddenCountMap.get(id) ?? 0,
      isCollapsed: collapsedIds.has(id),
      matchesFilter: !filterActive || directMatches.has(id)
    };
    positionedById.set(id, pos);
    positionedList.push(pos);

    const kids = (visibleChildrenMap.get(id) ?? []).filter((cid) => !guard.has(cid));
    if (kids.length === 0) {
      return;
    }

    const totalKidsWidth = kids.reduce(
      (acc, cid, idx) => acc + (subtreeWidth.get(cid) ?? NODE_WIDTH) + (idx > 0 ? H_GAP : 0),
      0
    );
    let cursorX = left + Math.max(0, (width - totalKidsWidth) / 2);
    for (const cid of kids) {
      guard.add(cid);
      const childW = subtreeWidth.get(cid) ?? NODE_WIDTH;
      place(cid, cursorX, layer + 1, guard);
      cursorX += childW + H_GAP;
    }
  };

  let rootCursorX = MARGIN_X;
  for (const rootId of visibleRoots) {
    place(rootId, rootCursorX, 0, new Set<string>([rootId]));
    rootCursorX += (subtreeWidth.get(rootId) ?? NODE_WIDTH) + ROOT_GAP;
  }

  const edges: PositionedEdge[] = [];
  const parallelGroups = new Map<string, { parent: PositionedNode; children: PositionedNode[]; iteration?: number }>();

  for (const edge of state.edges) {
    const from = positionedById.get(edge.fromId);
    const to = positionedById.get(edge.toId);
    if (!from || !to) {
      continue;
    }
    const fromX = from.x + from.width / 2;
    const fromY = from.y + from.height;
    const toX = to.x + to.width / 2;
    const toY = to.y;
    const midY = fromY + (toY - fromY) * 0.52;
    const path = `M ${fromX.toFixed(1)} ${fromY.toFixed(1)} C ${fromX.toFixed(1)} ${midY.toFixed(1)}, ${toX.toFixed(1)} ${midY.toFixed(1)}, ${toX.toFixed(1)} ${toY.toFixed(1)}`;
    const isParallel = edge.parallelGroupSize > 1;
    edges.push({ edge, fromX, fromY, toX, toY, path, isParallel });

    if (isParallel) {
      const key = `${edge.fromId}:${edge.iteration ?? "any"}`;
      const existing = parallelGroups.get(key);
      if (existing) {
        existing.children.push(to);
      } else {
        parallelGroups.set(key, { parent: from, children: [to], iteration: edge.iteration });
      }
    }
  }

  const parallelBadges: ParallelBadge[] = [];
  for (const [key, group] of parallelGroups.entries()) {
    if (group.children.length < 2) {
      continue;
    }
    const x = group.parent.x + group.parent.width / 2;
    const y = group.parent.y + group.parent.height + V_GAP * 0.48;
    parallelBadges.push({
      key,
      x,
      y,
      count: group.children.length,
      iteration: group.iteration
    });
  }

  return {
    nodes: positionedList,
    edges,
    parallelBadges,
    width: Math.max(600, maxX + MARGIN_X),
    height: Math.max(360, maxY + MARGIN_Y),
    matchedCount: directMatches.size,
    maxDurationMs
  };
}

export function computeTreeRows(
  state: CallGraphState,
  collapsedIds: ReadonlySet<string>,
  statusFilter: StatusFilter,
  searchQuery: string
): TreeLayout {
  const filterActive = statusFilter !== "all" || searchQuery.trim().length > 0;
  const directMatches = new Set<string>();
  const includedIds = new Set<string>();

  for (const node of Object.values(state.nodes)) {
    if (nodeMatchesFilter(node, statusFilter, searchQuery)) {
      directMatches.add(node.id);
      includedIds.add(node.id);
      let cursor = node.parentId;
      const guard = new Set<string>([node.id]);
      while (cursor && state.nodes[cursor] && !guard.has(cursor)) {
        guard.add(cursor);
        includedIds.add(cursor);
        cursor = state.nodes[cursor]!.parentId;
      }
    }
  }

  // Precompute max parallel gather fan-out spawned by each parent.
  const gatherCountByParent = new Map<string, number>();
  for (const edge of state.edges) {
    if (edge.parallelGroupSize > 1) {
      const prev = gatherCountByParent.get(edge.fromId) ?? 0;
      if (edge.parallelGroupSize > prev) {
        gatherCountByParent.set(edge.fromId, edge.parallelGroupSize);
      }
    }
  }

  let maxDurationMs = 1;
  for (const node of Object.values(state.nodes)) {
    if (node.durationMs > maxDurationMs) {
      maxDurationMs = node.durationMs;
    }
  }

  // Count descendants & descendant error nodes across the whole graph (so collapsed badges stay exact).
  const descendantErrorCache = new Map<string, number>();
  const countDescendantErrors = (id: string, guard: Set<string>): number => {
    const cached = descendantErrorCache.get(id);
    if (cached !== undefined) {
      return cached;
    }
    const node = state.nodes[id];
    if (!node) {
      return 0;
    }
    let errs = 0;
    for (const cid of node.childIds) {
      if (guard.has(cid)) {
        continue;
      }
      const child = state.nodes[cid];
      if (!child) {
        continue;
      }
      guard.add(cid);
      if (isNodeError(child)) {
        errs += 1;
      }
      errs += countDescendantErrors(cid, guard);
    }
    descendantErrorCache.set(id, errs);
    return errs;
  };

  const countIncludedDescendants = (id: string, guard: Set<string>): number => {
    const node = state.nodes[id];
    if (!node) {
      return 0;
    }
    let total = 0;
    for (const cid of node.childIds) {
      if (!includedIds.has(cid) || guard.has(cid)) {
        continue;
      }
      guard.add(cid);
      total += 1 + countIncludedDescendants(cid, guard);
    }
    return total;
  };

  // Compute full DFS error/retry lists for keyboard navigation and pill counts.
  const errorNodeIds: string[] = [];
  const retryNodeIds: string[] = [];
  const collectFullOrder = (id: string, guard: Set<string>): void => {
    const node = state.nodes[id];
    if (!node) {
      return;
    }
    if (isNodeError(node)) {
      errorNodeIds.push(id);
    }
    if (node.retryCount > 0) {
      retryNodeIds.push(id);
    }
    for (const cid of node.childIds) {
      if (guard.has(cid)) {
        continue;
      }
      guard.add(cid);
      collectFullOrder(cid, guard);
    }
  };
  for (const rootId of state.rootIds) {
    collectFullOrder(rootId, new Set<string>([rootId]));
  }

  // Compute per-root-tree time span for waterfall hairlines.
  const computeTreeSpan = (rootId: string): { minStart: number; spanMs: number; useWaterfall: boolean } => {
    const subtree: CallGraphNode[] = [];
    const visit = (id: string, guard: Set<string>): void => {
      const n = state.nodes[id];
      if (!n) {
        return;
      }
      subtree.push(n);
      for (const cid of n.childIds) {
        if (!guard.has(cid)) {
          guard.add(cid);
          visit(cid, guard);
        }
      }
    };
    visit(rootId, new Set<string>([rootId]));

    let minStart = Number.POSITIVE_INFINITY;
    let maxEnd = Number.NEGATIVE_INFINITY;
    const distinctStarts = new Set<number>();

    for (const n of subtree) {
      const s = Date.parse(n.startedAt);
      if (Number.isFinite(s)) {
        distinctStarts.add(s);
        if (s < minStart) {
          minStart = s;
        }
        const end = s + Math.max(0, n.durationMs || 0);
        if (end > maxEnd) {
          maxEnd = end;
        }
      }
    }

    const spanMs = maxEnd - minStart;
    const useWaterfall =
      subtree.length > 1 &&
      distinctStarts.size > 1 &&
      Number.isFinite(spanMs) &&
      spanMs > 0;
    return { minStart, spanMs, useWaterfall };
  };

  const rows: TreeRow[] = [];
  const matchedIds: string[] = [];

  for (const rootId of state.rootIds) {
    if (!includedIds.has(rootId)) {
      continue;
    }
    const timing = computeTreeSpan(rootId);

    const walk = (id: string, depthIndex: number, guard: Set<string>): void => {
      const node = state.nodes[id];
      if (!node || !includedIds.has(id)) {
        return;
      }
      const includedChildren = node.childIds.filter((cid) => includedIds.has(cid) && !guard.has(cid));
      const hasChildren = includedChildren.length > 0;
      const isCollapsed = hasChildren && collapsedIds.has(id);
      const hiddenDescendantCount = isCollapsed
        ? countIncludedDescendants(id, new Set<string>([id]))
        : 0;
      const descendantErrorCount = countDescendantErrors(id, new Set<string>([id]));
      const matchesFilter = !filterActive || directMatches.has(id);

      let barStartPct = 0;
      let barWidthPct = Math.max(2, Math.min(100, ((node.durationMs || 0) / maxDurationMs) * 100));
      if (timing.useWaterfall) {
        const s = Date.parse(node.startedAt);
        if (Number.isFinite(s)) {
          barStartPct = Math.max(0, Math.min(96, ((s - timing.minStart) / timing.spanMs) * 100));
          barWidthPct = Math.max(
            2,
            Math.min(100 - barStartPct, ((node.durationMs || 0) / timing.spanMs) * 100)
          );
        }
      }

      rows.push({
        node,
        depthIndex,
        hasChildren,
        isCollapsed,
        hiddenDescendantCount,
        descendantErrorCount,
        gatherChildCount: gatherCountByParent.get(id) ?? 0,
        matchesFilter,
        barStartPct,
        barWidthPct
      });

      if (matchesFilter && filterActive) {
        matchedIds.push(id);
      } else if (!filterActive) {
        matchedIds.push(id);
      }

      if (!isCollapsed) {
        for (const cid of includedChildren) {
          guard.add(cid);
          walk(cid, depthIndex + 1, guard);
        }
      }
    };

    walk(rootId, 0, new Set<string>([rootId]));
  }

  return {
    rows,
    matchedIds,
    errorNodeIds,
    retryNodeIds,
    maxDurationMs
  };
}

export function computeHealthyCollapsibleIds(state: CallGraphState): Set<string> {
  const hasIssueCache = new Map<string, boolean>();
  const subtreeHasIssue = (id: string, guard: Set<string>): boolean => {
    const cached = hasIssueCache.get(id);
    if (cached !== undefined) {
      return cached;
    }
    const node = state.nodes[id];
    if (!node) {
      return false;
    }
    let issue = isNodeError(node) || node.retryCount > 0 || node.status === "running";
    for (const cid of node.childIds) {
      if (guard.has(cid)) {
        continue;
      }
      guard.add(cid);
      if (subtreeHasIssue(cid, guard)) {
        issue = true;
      }
    }
    hasIssueCache.set(id, issue);
    return issue;
  };

  const collapsed = new Set<string>();
  for (const node of Object.values(state.nodes)) {
    if (node.childIds.length > 0 && !subtreeHasIssue(node.id, new Set<string>([node.id]))) {
      collapsed.add(node.id);
    }
  }
  return collapsed;
}
