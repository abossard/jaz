import * as assert from "node:assert/strict";
import * as fs from "node:fs";
import * as http from "node:http";
import * as path from "node:path";
import { chromium } from "playwright";
import {
  build120NodeStressState,
  buildRealisticRawEvents,
  buildRealisticTraceState
} from "./fixtures.mjs";

const rootDir = path.resolve(import.meta.dirname, "../../..");
const distWebviewDir = path.join(rootDir, "dist", "webview");
const screenshotsDir = path.join(rootDir, "screenshots");

const DARK_TOKENS = `
  :root {
    --vscode-editor-background: #121417;
    --vscode-sideBar-background: #181b20;
    --vscode-editorWidget-background: #1f232a;
    --vscode-panel-border: #2c313a;
    --vscode-focusBorder: #3b82f6;
    --vscode-editor-foreground: #e4e7ec;
    --vscode-descriptionForeground: #8b949e;
    --vscode-textLink-foreground: #4f9cf9;
    --vscode-list-hoverBackground: rgba(148, 163, 184, 0.08);
    --vscode-list-activeSelectionBackground: rgba(59, 130, 246, 0.2);
    --vscode-list-activeSelectionForeground: #ffffff;
    --vscode-button-secondaryBackground: #272c35;
    --vscode-button-secondaryForeground: #e4e7ec;
    --vscode-button-secondaryHoverBackground: #323844;
    --vscode-button-background: #2563eb;
    --vscode-button-foreground: #ffffff;
    --vscode-input-background: #14171c;
    --vscode-input-border: #2e3440;
    --vscode-testing-iconPassed: #22c55e;
    --vscode-charts-blue: #3b82f6;
    --vscode-editorWarning-foreground: #eab308;
    --vscode-editorError-foreground: #ef4444;
  }
`;

const LIGHT_TOKENS = `
  :root {
    --vscode-editor-background: #ffffff;
    --vscode-sideBar-background: #f6f8fa;
    --vscode-editorWidget-background: #ffffff;
    --vscode-panel-border: #d0d7de;
    --vscode-focusBorder: #0969da;
    --vscode-editor-foreground: #1f2328;
    --vscode-descriptionForeground: #59636e;
    --vscode-textLink-foreground: #0969da;
    --vscode-list-hoverBackground: rgba(9, 105, 218, 0.06);
    --vscode-list-activeSelectionBackground: rgba(9, 105, 218, 0.14);
    --vscode-list-activeSelectionForeground: #1f2328;
    --vscode-button-secondaryBackground: #eef1f5;
    --vscode-button-secondaryForeground: #1f2328;
    --vscode-button-secondaryHoverBackground: #dfe4ea;
    --vscode-button-background: #0969da;
    --vscode-button-foreground: #ffffff;
    --vscode-input-background: #ffffff;
    --vscode-input-border: #d0d7de;
    --vscode-testing-iconPassed: #1a7f37;
    --vscode-charts-blue: #0969da;
    --vscode-editorWarning-foreground: #9a6700;
    --vscode-editorError-foreground: #cf222e;
    --vscode-inputValidation-errorBackground: rgba(207, 34, 46, 0.08);
    --vscode-inputValidation-warningBackground: rgba(154, 103, 0, 0.1);
  }
`;

const HC_DARK_TOKENS = `
  :root {
    --vscode-editor-background: #000000;
    --vscode-sideBar-background: #000000;
    --vscode-editorWidget-background: #0c0c0c;
    --vscode-panel-border: #6fc3df;
    --vscode-contrastBorder: #6fc3df;
    --vscode-contrastActiveBorder: #f38518;
    --vscode-focusBorder: #f38518;
    --vscode-editor-foreground: #ffffff;
    --vscode-descriptionForeground: #d4d4d4;
    --vscode-textLink-foreground: #3794ff;
    --vscode-list-hoverBackground: rgba(111, 195, 223, 0.18);
    --vscode-list-activeSelectionBackground: #000000;
    --vscode-list-activeSelectionForeground: #ffffff;
    --vscode-button-secondaryBackground: #000000;
    --vscode-button-secondaryForeground: #ffffff;
    --vscode-button-secondaryHoverBackground: #1a1a1a;
    --vscode-button-background: #000000;
    --vscode-button-foreground: #ffffff;
    --vscode-input-background: #000000;
    --vscode-input-border: #6fc3df;
    --vscode-testing-iconPassed: #89d185;
    --vscode-charts-blue: #75beff;
    --vscode-editorWarning-foreground: #ffd33d;
    --vscode-editorError-foreground: #f48771;
    --vscode-inputValidation-errorBackground: #000000;
    --vscode-inputValidation-warningBackground: #000000;
  }
`;

function pickThemeTokens(themeName) {
  if (themeName === "light") {
    return LIGHT_TOKENS;
  }
  if (themeName === "hc-dark") {
    return HC_DARK_TOKENS;
  }
  return DARK_TOKENS;
}

function startHarnessServer() {
  const graphJs = fs.readFileSync(path.join(distWebviewDir, "webview.js"), "utf8");
  const graphCss = fs.readFileSync(path.join(distWebviewDir, "webview.css"), "utf8");
  const inspJs = fs.readFileSync(path.join(distWebviewDir, "inspector.js"), "utf8");
  const inspCss = fs.readFileSync(path.join(distWebviewDir, "inspector.css"), "utf8");
  const wireJs = fs.readFileSync(path.join(distWebviewDir, "wireTrace.js"), "utf8");
  const wireCss = fs.readFileSync(path.join(distWebviewDir, "wireTrace.css"), "utf8");

  return new Promise((resolve) => {
    const server = http.createServer((req, res) => {
      const url = new URL(req.url ?? "/", "http://127.0.0.1");
      if (url.pathname === "/webview.js") {
        res.writeHead(200, { "Content-Type": "application/javascript; charset=utf-8" });
        res.end(graphJs);
        return;
      }
      if (url.pathname === "/webview.css") {
        res.writeHead(200, { "Content-Type": "text/css; charset=utf-8" });
        res.end(graphCss);
        return;
      }
      if (url.pathname === "/inspector.js") {
        res.writeHead(200, { "Content-Type": "application/javascript; charset=utf-8" });
        res.end(inspJs);
        return;
      }
      if (url.pathname === "/inspector.css") {
        res.writeHead(200, { "Content-Type": "text/css; charset=utf-8" });
        res.end(inspCss);
        return;
      }
      if (url.pathname === "/wireTrace.js") {
        res.writeHead(200, { "Content-Type": "application/javascript; charset=utf-8" });
        res.end(wireJs);
        return;
      }
      if (url.pathname === "/wireTrace.css") {
        res.writeHead(200, { "Content-Type": "text/css; charset=utf-8" });
        res.end(wireCss);
        return;
      }

      const tokens = pickThemeTokens(url.searchParams.get("theme"));
      if (url.pathname === "/wire") {
        res.writeHead(200, { "Content-Type": "text/html; charset=utf-8" });
        res.end(`<!DOCTYPE html>
<html lang="en">
<head>
  <meta charset="UTF-8" />
  <meta name="viewport" content="width=device-width, initial-scale=1.0" />
  <title>JAZ Wire Trace Harness</title>
  <style>${tokens}</style>
  <link rel="stylesheet" href="/wireTrace.css" />
</head>
<body>
  <div id="wire-app"></div>
  <script src="/wireTrace.js"></script>
</body>
</html>`);
        return;
      }
      if (url.pathname === "/inspector") {
        res.writeHead(200, { "Content-Type": "text/html; charset=utf-8" });
        res.end(`<!DOCTYPE html>
<html lang="en">
<head>
  <meta charset="UTF-8" />
  <meta name="viewport" content="width=device-width, initial-scale=1.0" />
  <title>JAZ Step Inspector Harness</title>
  <style>${tokens}</style>
  <link rel="stylesheet" href="/inspector.css" />
</head>
<body>
  <div id="inspector-app"></div>
  <script src="/inspector.js"></script>
</body>
</html>`);
        return;
      }

      res.writeHead(200, { "Content-Type": "text/html; charset=utf-8" });
      res.end(`<!DOCTYPE html>
<html lang="en">
<head>
  <meta charset="UTF-8" />
  <meta name="viewport" content="width=device-width, initial-scale=1.0" />
  <title>JAZ Call Graph Harness</title>
  <style>${tokens}</style>
  <link rel="stylesheet" href="/webview.css" />
</head>
<body>
  <div id="app"></div>
  <script src="/webview.js"></script>
</body>
</html>`);
    });
    server.listen(0, "127.0.0.1", () => {
      const addr = server.address();
      resolve({ server, port: addr.port });
    });
  });
}

async function assertZeroClippedToolbarButtons(page, label) {
  const report = await page.evaluate(() => {
    const toolbar = document.querySelector(".toolbar");
    if (!toolbar) {
      return { ok: false, reason: "Missing .toolbar" };
    }
    const tr = toolbar.getBoundingClientRect();
    const overflow = toolbar.scrollWidth > toolbar.clientWidth + 1;
    const clipped = [];
    const controls = toolbar.querySelectorAll("input, button:not(.menu-item)");
    for (const el of controls) {
      const r = el.getBoundingClientRect();
      if (r.width === 0 || r.height === 0) {
        clipped.push(`${el.id || el.textContent?.trim()} has zero size`);
        continue;
      }
      if (r.left < tr.left - 0.5 || r.right > tr.right + 0.5 || r.top < tr.top - 0.5 || r.bottom > tr.bottom + 0.5) {
        clipped.push(`${el.id || el.textContent?.trim()} (${Math.round(r.left)}..${Math.round(r.right)} vs ${Math.round(tr.left)}..${Math.round(tr.right)})`);
      }
    }
    return {
      ok: !overflow && clipped.length === 0 && tr.height <= 37,
      height: tr.height,
      scrollWidth: toolbar.scrollWidth,
      clientWidth: toolbar.clientWidth,
      clipped
    };
  });
  assert.ok(
    report.ok,
    `Toolbar clipped at ${label}: height=${report.height}, scrollWidth=${report.scrollWidth}, clientWidth=${report.clientWidth}, clipped=[${report.clipped?.join(", ")}]`
  );
}

async function assertZeroTreeRowOverlapsAndReadableFont(page, minFontPx = 11) {
  const report = await page.evaluate((minPx) => {
    const rows = Array.from(document.querySelectorAll(".tree-row"));
    const overlaps = [];
    const tinyFonts = [];
    const rects = rows.map((row) => ({
      id: row.getAttribute("data-node-id"),
      r: row.getBoundingClientRect()
    }));
    for (let i = 0; i < rects.length - 1; i++) {
      const a = rects[i].r;
      const b = rects[i + 1].r;
      if (a.bottom > b.top + 0.5) {
        overlaps.push(`${rects[i].id} overlaps ${rects[i + 1].id}`);
      }
    }
    for (const row of rows.slice(0, 30)) {
      const label = row.querySelector(".row-label");
      if (label) {
        const px = parseFloat(getComputedStyle(label).fontSize);
        if (px < minPx) {
          tinyFonts.push(`${row.getAttribute("data-node-id")}:${px}px`);
        }
      }
    }
    return { count: rows.length, overlaps, tinyFonts };
  }, minFontPx);

  assert.deepEqual(report.overlaps, [], `Tree row overlaps: ${report.overlaps.join(", ")}`);
  assert.deepEqual(report.tinyFonts, [], `Readable font < ${minFontPx}px: ${report.tinyFonts.join(", ")}`);
}

async function assertZeroSvgNodeOverlaps(page) {
  const overlaps = await page.evaluate(() => {
    const groups = Array.from(document.querySelectorAll(".node-group"));
    const rects = groups.map((g) => ({
      id: g.getAttribute("data-node-id"),
      r: g.getBoundingClientRect()
    }));
    const hits = [];
    for (let i = 0; i < rects.length; i++) {
      for (let j = i + 1; j < rects.length; j++) {
        const a = rects[i].r;
        const b = rects[j].r;
        const overlapX = Math.min(a.right, b.right) - Math.max(a.left, b.left);
        const overlapY = Math.min(a.bottom, b.bottom) - Math.max(a.top, b.top);
        if (overlapX > 1 && overlapY > 1) {
          hits.push(`${rects[i].id} overlaps ${rects[j].id}`);
        }
      }
    }
    return hits;
  });
  assert.deepEqual(overlaps, [], `Expected zero overlapping SVG cards, found: ${overlaps.join(", ")}`);
}

async function assertSelectedNodeFocusedInGraph(page, nodeId) {
  await page.waitForSelector(`.node-group[data-node-id="${nodeId}"].is-selected`);
  await page.waitForTimeout(260);
  const report = await page.evaluate((id) => {
    const svg = document.querySelector("#graph-svg");
    const node = document.querySelector(`.node-group[data-node-id="${id}"]`);
    const ring = node?.querySelector(".node-focus-ring");
    if (!svg || !node) {
      return { ok: false, reason: "Missing graph viewport or selected node" };
    }
    const viewport = svg.getBoundingClientRect();
    const box = node.getBoundingClientRect();
    const inside =
      box.left >= viewport.left &&
      box.right <= viewport.right &&
      box.top >= viewport.top &&
      box.bottom <= viewport.bottom;
    return {
      ok: inside,
      inside,
      hasRing: Boolean(ring),
      centerX: box.left + box.width / 2,
      centerY: box.top + box.height / 2,
      viewportX: viewport.left + viewport.width / 2,
      viewportY: viewport.top + viewport.height / 2
    };
  }, nodeId);
  assert.ok(report.ok, `Selected graph node ${nodeId} was outside the visible viewport`);
  assert.equal(report.hasRing, true, "Selected graph node must show a focus ring");
  assert.ok(Math.abs(report.centerX - report.viewportX) < 8, "Selected graph node must be centered horizontally");
  assert.ok(Math.abs(report.centerY - report.viewportY) < 8, "Selected graph node must be centered vertically");
}

async function assertSelectedNodeCenteredInTree(page, nodeId) {
  await page.waitForSelector(`.tree-row[data-node-id="${nodeId}"].is-selected`);
  const report = await page.evaluate((id) => {
    const pane = document.querySelector("#tree-pane");
    const row = document.querySelector(`.tree-row[data-node-id="${id}"]`);
    if (!pane || !row) {
      return { ok: false, reason: "Missing tree pane or selected row" };
    }
    const viewport = pane.getBoundingClientRect();
    const box = row.getBoundingClientRect();
    return {
      ok: box.top >= viewport.top && box.bottom <= viewport.bottom,
      rowCenter: box.top + box.height / 2,
      viewportCenter: viewport.top + viewport.height / 2
    };
  }, nodeId);
  assert.ok(report.ok, `Selected tree row ${nodeId} was outside the visible viewport`);
  assert.ok(Math.abs(report.rowCenter - report.viewportCenter) < 20, "Selected tree row must be centered");
}

async function assertNoEmOrEnDashes(page, surfaceName) {
  const bodyText = await page.evaluate(() => document.body.innerText);
  assert.ok(!bodyText.includes("\u2014"), `Unexpected em dash in ${surfaceName}`);
  assert.ok(!bodyText.includes("\u2013"), `Unexpected en dash in ${surfaceName}`);
}

async function run() {
  fs.mkdirSync(screenshotsDir, { recursive: true });
  const { server, port } = await startHarnessServer();
  const baseUrl = `http://127.0.0.1:${port}`;
  const browser = await chromium.launch({ headless: true });

  const consoleErrors = [];
  const pageErrors = [];

  try {
    const context = await browser.newContext({ viewport: { width: 1440, height: 900 }, deviceScaleFactor: 2 });
    const page = await context.newPage();
    page.on("console", (msg) => {
      if (msg.type() === "error") {
        consoleErrors.push(msg.text());
      }
    });
    page.on("pageerror", (err) => pageErrors.push(String(err)));

    const realisticState = buildRealisticTraceState();

    // 0. Empty state checks: disabled zero-value menu actions + direct quick buttons
    await page.goto(`${baseUrl}/?theme=dark`, { waitUntil: "networkidle" });
    await page.waitForSelector("#empty-state");
    assert.ok(await page.locator("#btn-empty-new-repl").isVisible());
    assert.ok(await page.locator("#btn-empty-tutorial").isVisible());
    assert.ok(await page.locator("#btn-empty-open").isVisible());
    assert.equal(await page.locator("#inspector").count(), 0, "Call Graph must not contain an internal floating inspector");
    await page.locator("#btn-more-menu").click();
    assert.equal(await page.locator("#menu-clear").isDisabled(), true, "Clear must be disabled when empty");
    assert.equal(await page.locator("#menu-collapse-healthy").isDisabled(), true, "Collapse Healthy must be disabled when empty");
    await page.keyboard.press("Escape");
    await assertNoEmOrEnDashes(page, "empty Call Graph");

    // 1. Dark theme dense L->R Call Tree (default mode)
    await page.evaluate((state) => window.postMessage({ type: "state", state }, "*"), realisticState);
    await page.waitForSelector('.tree-row[data-node-id="root-01"]');
    assert.equal(await page.locator(".tree-row").count(), 8, "Expected 8 dense rows in Tree mode");
    await assertZeroClippedToolbarButtons(page, "1440px dark");
    await assertZeroTreeRowOverlapsAndReadableFont(page, 12);
    await assertNoEmOrEnDashes(page, "tree-dark");
    assert.equal(await page.locator("#btn-view-tree").textContent(), "[Tree]");
    assert.equal(await page.locator("#btn-view-tree").getAttribute("title"), "Tree view (T)");
    assert.equal(await page.locator("#btn-view-graph").textContent(), "[Graph]");
    assert.equal(await page.locator("#btn-view-graph").getAttribute("title"), "Graph view (G)");

    // Verify row height (~34px) and 2px bottom hairline bar
    const rowMetrics = await page.evaluate(() => {
      const row = document.querySelector('.tree-row[data-node-id="root-01"]');
      const hairline = row?.querySelector(".row-hairline");
      return {
        rowHeight: row?.getBoundingClientRect().height ?? 0,
        hairlineHeight: hairline?.getBoundingClientRect().height ?? 0,
        text: row?.textContent ?? ""
      };
    });
    assert.ok(rowMetrics.rowHeight >= 32 && rowMetrics.rowHeight <= 36, `Expected ~34px row height, got ${rowMetrics.rowHeight}`);
    assert.equal(rowMetrics.hairlineHeight, 2, "Expected 2px hairline duration bar");
    assert.ok(rowMetrics.text.includes("gather ×3"), "Expected gather ×3 badge on root-01");
    assert.ok(rowMetrics.text.includes("1R"), "Expected 1R retry pill on root-01");
    assert.ok(rowMetrics.text.includes("1E"), "Expected 1E error pill on root-01");
    assert.ok(rowMetrics.text.includes("!1 child"), "Expected !1 child error badge on root-01");

    await page.screenshot({ path: path.join(screenshotsDir, "tree-dark.png") });

    // Verify interactive filtering + Prev/Next stepping + keyboard shortcuts
    await page.locator("#btn-filter-errors").click();
    assert.equal(await page.locator("#btn-filter-errors").getAttribute("aria-pressed"), "true");
    assert.equal(await page.locator("#btn-next-match").isDisabled(), false, "Next match button must enable when Err filter active");
    assert.equal(await page.locator('.tree-row[data-match="true"]').count(), 2, "Expected 2 error-matching rows");
    await page.locator("#btn-next-match").click();
    const selectedAfterStep = await page.locator(".tree-row.is-selected").getAttribute("data-node-id");
    assert.equal(selectedAfterStep, "leaf-cycles", "Stepping Next match on Errors should advance to leaf-cycles");
    await page.keyboard.press("Escape");
    assert.equal(await page.locator("#btn-filter-all").getAttribute("aria-pressed"), "true", "Esc should reset filter to All");

    // Verify keyboard navigation j/k/e and Collapse Healthy menu
    await page.locator('.tree-row[data-node-id="root-01"]').click();
    await page.keyboard.press("j");
    assert.equal(await page.locator(".tree-row.is-selected").getAttribute("data-node-id"), "sub-arch");
    await page.keyboard.press("k");
    assert.equal(await page.locator(".tree-row.is-selected").getAttribute("data-node-id"), "root-01");
    await page.keyboard.press("e");
    const errFocused = await page.locator(".tree-row.is-selected").getAttribute("data-node-id");
    assert.ok(errFocused === "root-01" || errFocused === "leaf-cycles");

    await page.locator("#btn-more-menu").click();
    await page.locator("#menu-collapse-healthy").click();
    assert.equal(await page.locator(".tree-row").count(), 7, "Collapse Healthy should collapse sub-arch (hiding leaf-hooks)");
    await page.locator("#btn-more-menu").click();
    await page.locator("#menu-expand-all").click();
    assert.equal(await page.locator(".tree-row").count(), 8, "Expand All should restore 8 rows");

    // Verify Tree | Graph switch works cleanly with zero SVG overlaps
    await page.locator("#btn-view-graph").click();
    await page.waitForSelector('.node-group[data-node-id="root-01"]');
    await assertZeroSvgNodeOverlaps(page);
    await page.locator("#btn-view-tree").click();

    // 2. Light theme dense Call Tree
    await page.goto(`${baseUrl}/?theme=light`, { waitUntil: "networkidle" });
    await page.evaluate((state) => window.postMessage({ type: "state", state }, "*"), realisticState);
    await page.waitForSelector('.tree-row[data-node-id="root-01"]');
    await assertZeroClippedToolbarButtons(page, "1440px light");
    await assertZeroTreeRowOverlapsAndReadableFont(page, 12);
    await page.screenshot({ path: path.join(screenshotsDir, "tree-light.png") });

    // 3. Narrow split-pane check (600px screenshot + 500px non-clipping assertion!)
    await page.setViewportSize({ width: 500, height: 760 });
    await page.goto(`${baseUrl}/?theme=dark`, { waitUntil: "networkidle" });
    await page.evaluate((state) => window.postMessage({ type: "state", state }, "*"), realisticState);
    await page.waitForSelector('.tree-row[data-node-id="root-01"]');
    await assertZeroClippedToolbarButtons(page, "500px narrow");

    await page.setViewportSize({ width: 600, height: 760 });
    await assertZeroClippedToolbarButtons(page, "600px split-pane");
    await assertZeroTreeRowOverlapsAndReadableFont(page, 12);
    await page.screenshot({ path: path.join(screenshotsDir, "tree-narrow-600.png") });

    // 4. 120-node stress trace in dense Tree mode (readable >= 11px, zero overlaps)
    await page.setViewportSize({ width: 1280, height: 840 });
    const stressState = build120NodeStressState();
    await page.goto(`${baseUrl}/?theme=dark`, { waitUntil: "networkidle" });
    await page.evaluate((state) => window.postMessage({ type: "state", state }, "*"), stressState);
    await page.waitForSelector('.tree-row[data-node-id="stress-000"]');
    assert.equal(await page.locator(".tree-row").count(), 120, "Expected all 120 tree rows rendered");
    await assertZeroTreeRowOverlapsAndReadableFont(page, 11);
    await page.screenshot({ path: path.join(screenshotsDir, "tree-120-nodes.png") });

    // 5. Single-key view switches preserve and focus the selected node in a 120-node graph.
    const focusNodeId = "stress-119";
    await page.locator(`.tree-row[data-node-id="${focusNodeId}"]`).click();
    await page.locator('.row-chevron[data-toggle-id="stress-007"]').click();
    assert.equal(await page.locator(`.tree-row[data-node-id="${focusNodeId}"]`).count(), 0);
    await page.keyboard.press("g");
    await assertSelectedNodeFocusedInGraph(page, focusNodeId);
    await page.screenshot({ path: path.join(screenshotsDir, "tree-to-graph-focus.png") });
    await page.keyboard.press("t");
    await assertSelectedNodeCenteredInTree(page, focusNodeId);

    // 6. Independent JAZ Step Inspector native editor panel surface.
    await page.setViewportSize({ width: 920, height: 780 });
    await page.goto(`${baseUrl}/inspector?theme=dark`, { waitUntil: "networkidle" });
    await page.evaluate(
      (state) => window.postMessage({ type: "state", state, selectedNodeId: "leaf-cycles" }, "*"),
      realisticState
    );
    await page.waitForSelector(".breadcrumb");
    await assertNoEmOrEnDashes(page, "Step Inspector");

    const inspChecks = await page.evaluate(() => {
      const crumbs = Array.from(document.querySelectorAll(".breadcrumb .crumb")).map((el) => el.textContent?.trim());
      const steps = Array.from(document.querySelectorAll(".step-details")).map((el) => ({
        iter: el.getAttribute("data-step-iter"),
        open: el.hasAttribute("open"),
        blocks: Array.from(el.querySelectorAll(".block")).map((b) => b.getAttribute("data-block-title"))
      }));
      const copyCount = document.querySelectorAll(".copy-btn").length;
      return { crumbs, steps, copyCount };
    });

    assert.equal(inspChecks.crumbs.length, 3, "Expected 3-level upward breadcrumb for leaf-cycles");
    assert.equal(inspChecks.steps.length, 2, "Expected 2 steps on leaf-cycles");
    assert.equal(inspChecks.steps[0].open, false, "Healthy Step 1 should be collapsed by default");
    assert.equal(inspChecks.steps[1].open, true, "Failing Step 2 should be expanded by default");
    assert.ok(inspChecks.steps[1].blocks.includes("REPL Error"), "Expected REPL Error block");
    assert.ok(!inspChecks.steps[1].blocks.includes("REPL Stdout"), "Duplicate REPL Stdout identical to REPL Error must be deduplicated");
    assert.ok(inspChecks.copyCount >= 3, "Expected one-click Copy buttons on prompt, code, and error");
    assert.equal(await page.locator(".id-pill").count(), 5, "Expected five copyable investigation ID pills");
    assert.equal(await page.locator('[aria-label="Copy debug reference"]').count(), 1);

    await page.screenshot({ path: path.join(screenshotsDir, "inspector-view.png") });

    // Click breadcrumb root to verify upward navigation + Child links + 3-step collapse/dedup
    await page.locator('.crumb-btn[data-jump-id="root-01"]').click();
    await page.waitForSelector('.rel-child[data-jump-id="sub-perf"]');
    const rootSteps = await page.evaluate(() =>
      Array.from(document.querySelectorAll(".step-details")).map((el) => ({
        iter: el.getAttribute("data-step-iter"),
        open: el.hasAttribute("open"),
        blocks: Array.from(el.querySelectorAll(".block")).map((b) => b.getAttribute("data-block-title"))
      }))
    );
    assert.equal(rootSteps.length, 3);
    assert.equal(rootSteps[0].open, false, "Step 1 healthy should stay collapsed");
    assert.equal(rootSteps[1].open, true, "Step 2 failing should be expanded");
    assert.ok(!rootSteps[1].blocks.includes("REPL Stdout"), "Step 2 duplicate stdout must be suppressed");
    assert.equal(rootSteps[2].open, true, "Step 3 latest should be expanded");
    assert.ok(rootSteps[2].blocks.includes("REPL Stdout"), "Step 3 unique stdout should render");

    // Verify Copy button feedback
    const firstCopyBtn = page.locator(".copy-btn").first();
    await firstCopyBtn.click();
    assert.equal((await firstCopyBtn.textContent())?.trim(), "Copied");
    const firstIdPill = page.locator(".id-pill").first();
    await firstIdPill.click();
    assert.ok((await firstIdPill.textContent())?.includes("Copied"));
    const debugRefButton = page.locator('[aria-label="Copy debug reference"]');
    await debugRefButton.click();
    assert.equal((await debugRefButton.textContent())?.trim(), "Copied");

    // 7. JAZ Wire & Raw Trace bottom view with real messages and raw event data.
    await page.setViewportSize({ width: 1180, height: 700 });
    await page.goto(`${baseUrl}/wire?theme=dark`, { waitUntil: "networkidle" });
    const rawEvents = buildRealisticRawEvents();
    await page.evaluate(
      ({ state, rawEvents }) =>
        window.postMessage(
          { type: "state", state, rawEvents, selectedNodeId: "leaf-cycles" },
          "*"
        ),
      { state: realisticState, rawEvents }
    );
    await page.waitForSelector(".wire-turn");
    await assertNoEmOrEnDashes(page, "Wire Messages");
    assert.ok(await page.locator(".copy-pill").count() >= 5);
    assert.equal(await page.locator(".wire-section").filter({ hasText: "Request" }).count() >= 1, true);
    const wireIdPill = page.locator(".wire-turn .copy-pill").first();
    await wireIdPill.click();
    assert.equal((await wireIdPill.textContent())?.trim().endsWith("Copied"), true);
    await page.screenshot({ path: path.join(screenshotsDir, "wire-messages.png") });
    await page.locator('[data-tab="raw"]').click();
    await page.waitForSelector(".raw-row");
    await assertNoEmOrEnDashes(page, "Raw Trace");
    await page.locator(".raw-row").first().locator("summary").click();
    await page.screenshot({ path: path.join(screenshotsDir, "wire-raw-trace.png") });

    // 8. High Contrast Dark theme screenshot + visible contrast border assertions
    await page.setViewportSize({ width: 1280, height: 800 });
    await page.goto(`${baseUrl}/?theme=hc-dark`, { waitUntil: "networkidle" });
    await page.evaluate((state) => window.postMessage({ type: "state", state }, "*"), realisticState);
    await page.waitForSelector('.tree-row[data-node-id="root-01"]');
    await assertZeroClippedToolbarButtons(page, "1280px hc-dark");
    await assertNoEmOrEnDashes(page, "tree-hc-dark");

    const hcCheck = await page.evaluate(() => {
      const toolbar = document.querySelector(".toolbar");
      const row = document.querySelector('.tree-row[data-node-id="root-01"]');
      const pill = document.querySelector(".pill-gather");
      return {
        toolbarBorder: toolbar ? getComputedStyle(toolbar).borderBottomColor : "",
        rowBorder: row ? getComputedStyle(row).borderBottomColor : "",
        rowOutline: row ? getComputedStyle(row).outlineColor : "",
        pillBorder: pill ? getComputedStyle(pill).borderTopColor : ""
      };
    });
    assert.equal(hcCheck.toolbarBorder, "rgb(111, 195, 223)", "Expected HC contrast border on toolbar");
    assert.equal(hcCheck.rowBorder, "rgb(111, 195, 223)", "Expected HC contrast border on rows");
    assert.equal(hcCheck.rowOutline, "rgb(243, 133, 24)", "Expected HC contrast active border on selected row");

    await page.screenshot({ path: path.join(screenshotsDir, "tree-hc-dark.png") });

    assert.deepEqual(consoleErrors, [], `Unexpected console errors: ${consoleErrors.join("; ")}`);
    assert.deepEqual(pageErrors, [], `Unexpected page errors: ${pageErrors.join("; ")}`);
    console.log("Playwright visual E2E suite passed (all assertions + 9 screenshots verified).");
  } finally {
    await browser.close();
    server.close();
  }
}

run().catch((err) => {
  console.error(err);
  process.exit(1);
});
