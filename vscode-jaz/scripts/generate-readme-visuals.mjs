import * as assert from "node:assert/strict";
import * as crypto from "node:crypto";
import * as fs from "node:fs";
import * as http from "node:http";
import { createRequire } from "node:module";
import * as path from "node:path";
import * as vm from "node:vm";
import esbuild from "esbuild";
import { chromium } from "playwright";

const extRoot = path.resolve(import.meta.dirname, "..");
const repoRoot = path.resolve(extRoot, "..");
const distWebviewDir = path.join(extRoot, "dist", "webview");
const outDir = path.join(repoRoot, "docs", "images");
const notebookPath = path.join(repoRoot, "examples", "jaz-tutorial.jaznb");
const tracePath = path.join(repoRoot, "examples", "jaz-tutorial-trace.jsonl");

const DARK_FLUENT_TOKENS = `
  :root {
    --vscode-editor-background: #0d1117;
    --vscode-sideBar-background: #131922;
    --vscode-editorWidget-background: #171f2b;
    --vscode-panel-border: #253041;
    --vscode-focusBorder: #0078d4;
    --vscode-editor-foreground: #e6edf3;
    --vscode-descriptionForeground: #8b9bb0;
    --vscode-textLink-foreground: #50e6ff;
    --vscode-button-secondaryBackground: #1f2937;
    --vscode-button-secondaryForeground: #e6edf3;
    --vscode-button-secondaryHoverBackground: #2a374a;
    --vscode-button-background: #0078d4;
    --vscode-button-foreground: #ffffff;
    --vscode-input-background: #0f151e;
    --vscode-input-border: #293548;
    --vscode-testing-iconPassed: #22c55e;
    --vscode-charts-blue: #38bdf8;
    --vscode-editorWarning-foreground: #eab308;
    --vscode-editorError-foreground: #f87171;
    --vscode-font-family: "Segoe UI", -apple-system, BlinkMacSystemFont, "Inter", sans-serif;
    --vscode-editor-font-family: "Cascadia Code", "JetBrains Mono", ui-monospace, SFMono-Regular, Menlo, monospace;
  }
`;

function loadTraceReducer() {
  const req = createRequire(import.meta.url);
  const built = esbuild.buildSync({
    entryPoints: [path.join(extRoot, "src", "protocol", "traceReducer.ts")],
    bundle: true,
    format: "cjs",
    platform: "node",
    write: false
  });
  const mod = { exports: {} };
  vm.runInNewContext(built.outputFiles[0].text, {
    module: mod,
    exports: mod.exports,
    require: req
  });
  return mod.exports;
}

function escapeHtml(text) {
  return String(text)
    .replace(/&/g, "&amp;")
    .replace(/</g, "&lt;")
    .replace(/>/g, "&gt;")
    .replace(/"/g, "&quot;");
}

function highlightCSharp(code) {
  const escaped = escapeHtml(code);
  const tokens = [];
  const placeholder = (html) => {
    const id = `\u0000T${tokens.length}\u0000`;
    tokens.push(html);
    return id;
  };
  let text = escaped
    .replace(/(\/\/[^\n]*)/g, (m) => placeholder(`<span class="tok-cmt">${m}</span>`))
    .replace(/(&quot;(?:\\.|[^&]|&(?!quot;))*?&quot;)/g, (m) => placeholder(`<span class="tok-str">${m}</span>`))
    .replace(/\b(var|new|return|try|catch|await|for|if|int|string|bool|double|void|using)\b/g, '<span class="tok-kw">$1</span>')
    .replace(/\b(List|Console|Math|File|Exception|Enumerable)\b/g, '<span class="tok-type">$1</span>')
    .replace(/\b(\d+(?:\.\d+)?)\b/g, '<span class="tok-num">$1</span>');
  text = text.replace(/\u0000T(\d+)\u0000/g, (_m, i) => tokens[Number(i)]);
  return text;
}

function buildHeroHtml() {
  return `<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="UTF-8" />
<style>
  * { box-sizing: border-box; margin: 0; padding: 0; }
  body {
    width: 1120px;
    height: 360px;
    background: #0b1220;
    color: #f0f6fc;
    font-family: "Segoe UI", -apple-system, BlinkMacSystemFont, "Inter", sans-serif;
    overflow: hidden;
    position: relative;
  }
  .grid-bg {
    position: absolute;
    inset: 0;
    background-image:
      linear-gradient(to right, rgba(80, 230, 255, 0.045) 1px, transparent 1px),
      linear-gradient(to bottom, rgba(80, 230, 255, 0.045) 1px, transparent 1px);
    background-size: 32px 32px;
  }
  .top-accent {
    position: absolute;
    top: 0;
    left: 0;
    right: 0;
    height: 3px;
    background: linear-gradient(90deg, #0078d4 0%, #50e6ff 48%, #512bd4 100%);
  }
  .frame {
    position: relative;
    z-index: 1;
    display: grid;
    grid-template-columns: 1.25fr 0.95fr;
    gap: 32px;
    height: 100%;
    padding: 36px 44px 30px;
    align-items: center;
  }
  .left {
    display: flex;
    flex-direction: column;
    gap: 16px;
  }
  .brand-row {
    display: flex;
    align-items: center;
    gap: 12px;
  }
  .mark {
    width: 36px;
    height: 36px;
    border-radius: 8px;
    background: #102038;
    border: 1px solid #1f3b5c;
    display: grid;
    place-items: center;
  }
  .pills {
    display: flex;
    flex-wrap: wrap;
    gap: 8px;
  }
  .pill {
    font-size: 11.5px;
    font-weight: 600;
    letter-spacing: 0.01em;
    padding: 4px 10px;
    border-radius: 999px;
    border: 1px solid #22354f;
    background: #111c2e;
    color: #c8dcf4;
  }
  .pill.accent {
    border-color: rgba(0, 120, 212, 0.75);
    background: rgba(0, 120, 212, 0.16);
    color: #7cc9ff;
  }
  h1 {
    font-size: 40px;
    font-weight: 700;
    line-height: 1.08;
    letter-spacing: -0.025em;
    color: #ffffff;
  }
  .lead {
    font-size: 16.5px;
    line-height: 1.5;
    color: #a8bdd4;
    max-width: 540px;
  }
  .meta-line {
    display: flex;
    align-items: center;
    gap: 10px;
    font-size: 11px;
    color: #829bb5;
    margin-top: 4px;
    white-space: nowrap;
    font-family: "Cascadia Code", "JetBrains Mono", ui-monospace, monospace;
  }
  .meta-dot {
    width: 6px;
    height: 6px;
    border-radius: 50%;
    background: #22c55e;
    display: inline-block;
    margin-right: 6px;
  }
  .right {
    background: #0f1726;
    border: 1px solid #22324a;
    border-radius: 10px;
    padding: 18px 20px;
    display: flex;
    flex-direction: column;
    gap: 12px;
  }
  .card-head {
    display: flex;
    justify-content: space-between;
    align-items: center;
    font-size: 12px;
    color: #8ba3be;
    border-bottom: 1px solid #1d2b40;
    padding-bottom: 10px;
    font-family: "Cascadia Code", ui-monospace, monospace;
  }
  .card-head strong {
    color: #e6edf3;
    font-weight: 600;
  }
  .step-list {
    display: flex;
    flex-direction: column;
    gap: 8px;
  }
  .step-row {
    display: grid;
    grid-template-columns: 10px 1fr auto;
    align-items: center;
    gap: 10px;
    padding: 8px 10px;
    border-radius: 6px;
    background: #131e30;
    border: 1px solid #1e2d44;
    font-family: "Cascadia Code", ui-monospace, monospace;
    font-size: 12px;
  }
  .step-row.highlight {
    border-color: rgba(0, 120, 212, 0.7);
    background: rgba(0, 120, 212, 0.12);
  }
  .dot { width: 8px; height: 8px; border-radius: 50%; }
  .dot-blue { background: #38bdf8; }
  .dot-green { background: #22c55e; }
  .dot-indigo { background: #818cf8; }
  .dot-amber { background: #fbbf24; }
  .step-title { color: #e6edf3; }
  .step-meta { color: #7e97b3; font-size: 11px; font-variant-numeric: tabular-nums; }
  .code-foot {
    font-family: "Cascadia Code", ui-monospace, monospace;
    font-size: 11.5px;
    color: #8ec5ff;
    background: #0a101b;
    border: 1px solid #1c2a3f;
    border-radius: 6px;
    padding: 9px 11px;
  }
  .code-foot span { color: #6e86a3; }
</style>
</head>
<body>
  <div class="grid-bg"></div>
  <div class="top-accent"></div>
  <div class="frame">
    <div class="left">
      <div class="brand-row">
        <div class="mark">
          <svg width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="#50e6ff" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">
            <rect x="3" y="3" width="7" height="7" rx="1.5" stroke="#0078d4" fill="rgba(0,120,212,0.22)" />
            <rect x="14" y="3" width="7" height="7" rx="1.5" stroke="#50e6ff" />
            <rect x="14" y="14" width="7" height="7" rx="1.5" stroke="#818cf8" />
            <path d="M10 6.5h4M17.5 10v4M6.5 10v7.5H14" stroke="#7cc9ff" />
          </svg>
        </div>
        <div class="pills">
          <span class="pill accent">.NET 11 NativeAOT</span>
          <span class="pill">Microsoft Foundry</span>
          <span class="pill">GitHub Copilot</span>
          <span class="pill">VS Code</span>
        </div>
      </div>
      <h1>JAZ for .NET 11</h1>
      <p class="lead">
        Iterative C# REPL agents with recursive parallel fan-out, Microsoft Entra ID authentication, and native Visual Studio Code observability.
      </p>
      <div class="meta-line">
        <span><i class="meta-dot"></i>AST C# REPL without Roslyn</span>
        <span>·</span>
        <span>Independent .NET 11 port of jaz-lang/jaz</span>
        <span>·</span>
        <span>Apache-2.0</span>
      </div>
    </div>
    <div class="right">
      <div class="card-head">
        <strong>examples/jaz-tutorial.jaznb</strong>
        <span>jaz --serve-stdio</span>
      </div>
      <div class="step-list">
        <div class="step-row">
          <span class="dot dot-green"></span>
          <span class="step-title">csharp · latenciesMs.Average()</span>
          <span class="step-meta">149.1 · 2ms</span>
        </div>
        <div class="step-row">
          <span class="dot dot-blue"></span>
          <span class="step-title">p95Estimate: int &lt;- nearest-rank</span>
          <span class="step-meta">540 · 1 step</span>
        </div>
        <div class="step-row highlight">
          <span class="dot dot-indigo"></span>
          <span class="step-title">auditReport · gather &times;3 &rarr; &times;2</span>
          <span class="step-meta">depth 3 · 6 calls</span>
        </div>
        <div class="step-row">
          <span class="dot dot-amber"></span>
          <span class="step-title">File.ReadAllText("/etc/hosts")</span>
          <span class="step-meta">blocked</span>
        </div>
      </div>
      <div class="code-foot">
        <span>$</span> jaz --backend foundry --model gpt-5-mini
      </div>
    </div>
  </div>
</body>
</html>`;
}

function buildTutorialNotebookHtml(notebook, traceEvents) {
  const byId = new Map();
  for (const ev of traceEvents) {
    if (ev.span === "repl_user" && ev.stage === "exit") {
      byId.set(ev.invokeId, ev);
    } else if (ev.span === "invoke" && ev.stage === "exit") {
      byId.set(ev.invokeId, ev);
    }
  }

  const csCell1 = notebook.cells[2].value;
  const csOut1 = byId.get("cell-cs-1");
  const inspectCell = notebook.cells[4].value;
  const p95Cell = notebook.cells[6].value;
  const p95Out = byId.get("inv-02");
  const auditCell = notebook.cells[12].value;
  const auditOut = byId.get("inv-06");
  const sandboxCell = notebook.cells[23].value;
  const sandboxOut = byId.get("cell-cs-24");

  const auditPreview = (auditOut?.returnValue ?? "")
    .split("\n")
    .filter((l) => l.trim().startsWith("-"))
    .slice(0, 3)
    .join("\n");

  return `<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="UTF-8" />
<style>
  * { box-sizing: border-box; margin: 0; padding: 0; }
  body {
    width: 1060px;
    background: #141921;
    color: #e6edf3;
    font-family: "Segoe UI", -apple-system, BlinkMacSystemFont, "Inter", sans-serif;
    padding: 0;
  }
  .window {
    border: 1px solid #263244;
    background: #0d1117;
    overflow: hidden;
  }
  .titlebar {
    height: 36px;
    background: #131922;
    border-bottom: 1px solid #232f40;
    display: flex;
    align-items: center;
    justify-content: space-between;
    padding: 0 14px;
    font-size: 12px;
    color: #9bb0c7;
  }
  .tab-bar {
    display: flex;
    align-items: center;
    gap: 10px;
  }
  .tab {
    background: #0d1117;
    border: 1px solid #232f40;
    border-bottom-color: #0d1117;
    color: #f0f6fc;
    padding: 5px 12px;
    border-radius: 5px 5px 0 0;
    font-weight: 600;
    font-size: 12px;
    display: flex;
    align-items: center;
    gap: 7px;
  }
  .tab-dot { width: 8px; height: 8px; border-radius: 2px; background: #0078d4; }
  .kernel-pill {
    font-family: "Cascadia Code", ui-monospace, monospace;
    font-size: 11px;
    color: #7cc9ff;
    background: rgba(0, 120, 212, 0.14);
    border: 1px solid rgba(0, 120, 212, 0.45);
    padding: 3px 9px;
    border-radius: 999px;
  }
  .nb-toolbar {
    height: 34px;
    background: #101620;
    border-bottom: 1px solid #212c3d;
    display: flex;
    align-items: center;
    gap: 16px;
    padding: 0 16px;
    font-size: 11.5px;
    color: #9cb2ca;
  }
  .tb-btn {
    display: inline-flex;
    align-items: center;
    gap: 5px;
    font-weight: 500;
  }
  .tb-btn.primary { color: #50e6ff; }
  .cells {
    padding: 14px 18px 18px;
    display: flex;
    flex-direction: column;
    gap: 12px;
  }
  .cell {
    border: 1px solid #222e40;
    border-radius: 6px;
    background: #121822;
    overflow: hidden;
  }
  .cell.active {
    border-color: #0078d4;
  }
  .cell-header {
    display: flex;
    justify-content: space-between;
    align-items: center;
    padding: 5px 12px;
    background: #161e2b;
    border-bottom: 1px solid #202b3c;
    font-size: 11px;
    color: #8ea5bf;
    font-family: "Cascadia Code", ui-monospace, monospace;
  }
  .cell-left { display: flex; align-items: center; gap: 8px; }
  .check { color: #22c55e; font-weight: 700; }
  .lang {
    padding: 1px 6px;
    border-radius: 4px;
    background: #1d293b;
    color: #c8dcf4;
    font-size: 10.5px;
  }
  .lang.prompt { background: rgba(0, 120, 212, 0.2); color: #7cc9ff; }
  pre.code {
    padding: 10px 14px;
    font-family: "Cascadia Code", "JetBrains Mono", ui-monospace, monospace;
    font-size: 12px;
    line-height: 1.48;
    color: #e6edf3;
    white-space: pre-wrap;
    word-break: break-word;
  }
  .tok-kw { color: #569cd6; }
  .tok-type { color: #4ec9b0; }
  .tok-str { color: #ce9178; }
  .tok-num { color: #b5cea8; }
  .tok-cmt { color: #6a9955; }
  .output {
    border-top: 1px solid #1f2b3c;
    background: #0b1018;
    padding: 8px 14px;
    font-family: "Cascadia Code", ui-monospace, monospace;
    font-size: 11.5px;
    line-height: 1.45;
    color: #cbd8e6;
    white-space: pre-wrap;
  }
  .out-badge {
    display: inline-block;
    margin-top: 4px;
    padding: 2px 7px;
    border-radius: 4px;
    background: rgba(34, 197, 94, 0.14);
    border: 1px solid rgba(34, 197, 94, 0.35);
    color: #86efac;
    font-size: 11px;
  }
  .out-badge.warn {
    background: rgba(234, 179, 8, 0.14);
    border-color: rgba(234, 179, 8, 0.4);
    color: #fde047;
  }
  .grid-two {
    display: grid;
    grid-template-columns: 1fr 1fr;
    gap: 12px;
  }
  .statusbar {
    height: 24px;
    background: #0078d4;
    color: #ffffff;
    display: flex;
    align-items: center;
    justify-content: space-between;
    padding: 0 12px;
    font-size: 11px;
    font-weight: 500;
  }
</style>
</head>
<body>
  <div class="window">
    <div class="titlebar">
      <div class="tab-bar">
        <div class="tab"><span class="tab-dot"></span>examples/jaz-tutorial.jaznb</div>
        <span>Recorded run: examples/jaz-tutorial-trace.jsonl</span>
      </div>
      <div class="kernel-pill">JAZ (.NET 11 C# REPL) · copilot · claude-haiku-5.5</div>
    </div>
    <div class="nb-toolbar">
      <span class="tb-btn primary">&#9654; Execute All</span>
      <span class="tb-btn">+ Code</span>
      <span class="tb-btn">+ Markdown</span>
      <span class="tb-btn">Open Call Graph</span>
      <span class="tb-btn">Select Backend / Model</span>
      <span class="tb-btn">Clear Conversation</span>
    </div>
    <div class="cells">
      <div class="cell">
        <div class="cell-header">
          <div class="cell-left"><span class="check">&#10003;</span><span>[1]</span><span>1. Stateful C# REPL and LINQ</span></div>
          <div><span class="lang">csharp</span> · ${Math.max(1, Math.round(csOut1?.elapsedMs ?? 2))}ms</div>
        </div>
        <pre class="code">${highlightCSharp(csCell1)}</pre>
        <div class="output">${escapeHtml((csOut1?.stdout ?? "").trim())}
<span class="out-badge">return: ${escapeHtml(csOut1?.returnValue ?? "149.1")} (double)</span></div>
      </div>

      <div class="grid-two">
        <div class="cell">
          <div class="cell-header">
            <div class="cell-left"><span class="check">&#10003;</span><span>[2]</span><span>2. Agent-Facing Inspection</span></div>
            <div><span class="lang prompt">jaz-prompt</span> · 1ms</div>
          </div>
          <pre class="code">${escapeHtml(inspectCell)}</pre>
          <div class="output">slowRequests (IEnumerable): [540, 310]</div>
        </div>

        <div class="cell">
          <div class="cell-header">
            <div class="cell-left"><span class="check">&#10003;</span><span>[3]</span><span>3. Typed Capture</span></div>
            <div><span class="lang prompt">jaz-prompt</span> · ${((p95Out?.elapsedMs ?? 6560) / 1000).toFixed(1)}s</div>
          </div>
          <pre class="code">${escapeHtml(p95Cell.slice(0, 128))}...</pre>
          <div class="output"><span class="out-badge">p95Estimate = ${escapeHtml(p95Out?.returnValue ?? "540")} (int) · 1 step</span></div>
        </div>
      </div>

      <div class="cell active">
        <div class="cell-header">
          <div class="cell-left"><span class="check">&#10003;</span><span>[5]</span><span>5. Recursive Map-Reduce with Parallel gather(ainvoke(...))</span></div>
          <div><span class="lang prompt">jaz-prompt</span> · depth 3 · 6 calls · ${((auditOut?.elapsedMs ?? 42379) / 1000).toFixed(1)}s</div>
        </div>
        <pre class="code">${escapeHtml(auditCell.slice(0, 255))}...</pre>
        <div class="output">${escapeHtml(auditPreview)}
<span class="out-badge">auditReport (string) · gather &times;3 &rarr; gather &times;2</span></div>
      </div>

      <div class="cell">
        <div class="cell-header">
          <div class="cell-left"><span class="check">&#10003;</span><span>[8]</span><span>8. Fail-Closed File Sandbox Verification</span></div>
          <div><span class="lang">csharp</span> · ${Math.max(1, Math.round(sandboxOut?.elapsedMs ?? 1))}ms</div>
        </div>
        <pre class="code">${highlightCSharp(sandboxCell)}</pre>
        <div class="output">${escapeHtml((sandboxOut?.stdout ?? "").trim())}
<span class="out-badge warn">return: ${escapeHtml(sandboxOut?.returnValue ?? "blocked")} (string)</span></div>
      </div>
    </div>
    <div class="statusbar">
      <span>JAZ: copilot · claude-haiku-5.5</span>
      <span>14 cells executed · 0 failed cells · NativeAOT net11.0</span>
    </div>
  </div>
</body>
</html>`;
}

function startStaticWebviewServer() {
  const webviewJs = fs.readFileSync(path.join(distWebviewDir, "webview.js"), "utf8");
  const webviewCss = fs.readFileSync(path.join(distWebviewDir, "webview.css"), "utf8");
  const inspJs = fs.readFileSync(path.join(distWebviewDir, "inspector.js"), "utf8");
  const inspCss = fs.readFileSync(path.join(distWebviewDir, "inspector.css"), "utf8");
  const wireJs = fs.readFileSync(path.join(distWebviewDir, "wireTrace.js"), "utf8");
  const wireCss = fs.readFileSync(path.join(distWebviewDir, "wireTrace.css"), "utf8");

  return new Promise((resolve) => {
    const server = http.createServer((req, res) => {
      const url = new URL(req.url ?? "/", "http://127.0.0.1");
      if (url.pathname === "/webview.js") {
        res.writeHead(200, { "Content-Type": "application/javascript; charset=utf-8" });
        res.end(webviewJs);
        return;
      }
      if (url.pathname === "/webview.css") {
        res.writeHead(200, { "Content-Type": "text/css; charset=utf-8" });
        res.end(webviewCss);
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
      if (url.pathname === "/inspector") {
        res.writeHead(200, { "Content-Type": "text/html; charset=utf-8" });
        res.end(`<!DOCTYPE html><html lang="en"><head><meta charset="UTF-8"/><style>${DARK_FLUENT_TOKENS}</style><link rel="stylesheet" href="/inspector.css"/></head><body><div id="inspector-app"></div><script src="/inspector.js"></script></body></html>`);
        return;
      }
      if (url.pathname === "/wire") {
        res.writeHead(200, { "Content-Type": "text/html; charset=utf-8" });
        res.end(`<!DOCTYPE html><html lang="en"><head><meta charset="UTF-8"/><style>${DARK_FLUENT_TOKENS}</style><link rel="stylesheet" href="/wireTrace.css"/></head><body><div id="wire-app"></div><script src="/wireTrace.js"></script></body></html>`);
        return;
      }
      res.writeHead(200, { "Content-Type": "text/html; charset=utf-8" });
      res.end(`<!DOCTYPE html><html lang="en"><head><meta charset="UTF-8"/><style>${DARK_FLUENT_TOKENS}</style><link rel="stylesheet" href="/webview.css"/></head><body><div id="app"></div><script src="/webview.js"></script></body></html>`);
    });
    server.listen(0, "127.0.0.1", () => {
      resolve({ server, port: server.address().port });
    });
  });
}

async function run() {
  fs.mkdirSync(outDir, { recursive: true });

  const notebook = JSON.parse(fs.readFileSync(notebookPath, "utf8"));
  const traceRaw = fs.readFileSync(tracePath, "utf8");
  const traceEvents = traceRaw
    .split("\n")
    .filter((l) => l.trim())
    .map((l) => JSON.parse(l));

  const { createEmptyCallGraphState, reduceTraceEvent } = loadTraceReducer();
  let state = {
    ...createEmptyCallGraphState("jaz-tutorial-run"),
    sourceFile: "examples/jaz-tutorial-trace.jsonl",
    sourceFormat: "jsonl"
  };
  for (const ev of traceEvents) {
    state = reduceTraceEvent(state, ev);
  }
  state = {
    ...state,
    sessionId: "jaz-tutorial-run",
    sourceFile: "examples/jaz-tutorial-trace.jsonl",
    sourceFormat: "jsonl"
  };

  const { server, port } = await startStaticWebviewServer();
  const baseUrl = `http://127.0.0.1:${port}`;
  const browser = await chromium.launch({ headless: true });

  const consoleErrors = [];
  const pageErrors = [];

  try {
    const context = await browser.newContext({
      viewport: { width: 1120, height: 360 },
      deviceScaleFactor: 2
    });
    const page = await context.newPage();
    page.on("console", (msg) => {
      if (msg.type() === "error") consoleErrors.push(msg.text());
    });
    page.on("pageerror", (err) => pageErrors.push(String(err)));

    // 1. Hero banner
    await page.setContent(buildHeroHtml(), { waitUntil: "load" });
    await page.screenshot({ path: path.join(outDir, "hero-banner.png") });

    // 2. Tutorial notebook visual (real cells + real recorded outputs)
    await page.setViewportSize({ width: 1060, height: 820 });
    await page.setContent(buildTutorialNotebookHtml(notebook, traceEvents), { waitUntil: "load" });
    const nbBox = await page.locator(".window").boundingBox();
    assert.ok(nbBox, "Expected notebook window bounding box");
    await page.setViewportSize({ width: 1060, height: Math.ceil(nbBox.height) });
    await page.screenshot({ path: path.join(outDir, "tutorial-notebook.png") });

    // 3. Real compiled Call Graph Tree waterfall fed with real tutorial trace
    await page.setViewportSize({ width: 1040, height: 680 });
    await page.goto(`${baseUrl}/`, { waitUntil: "networkidle" });
    await page.evaluate(
      (payload) => window.postMessage({ type: "state", state: payload, selectedNodeId: "inv-08" }, "*"),
      state
    );
    await page.waitForSelector(".tree-row");
    const rowCount = await page.locator(".tree-row").count();
    assert.ok(rowCount >= 18, `Expected >= 18 tutorial call tree rows, got ${rowCount}`);
    await page.screenshot({ path: path.join(outDir, "tutorial-call-tree.png") });

    // 4. Real compiled Step Inspector focused on depth-2 Performance node (with breadcrumb & 2 gather children)
    await page.setViewportSize({ width: 1040, height: 620 });
    await page.goto(`${baseUrl}/inspector`, { waitUntil: "networkidle" });
    await page.evaluate(
      (payload) => window.postMessage({ type: "state", state: payload, selectedNodeId: "inv-08" }, "*"),
      state
    );
    await page.waitForSelector(".breadcrumb");
    await page.screenshot({ path: path.join(outDir, "tutorial-step-inspector.png") });

    // 5. Real compiled Wire & Raw Trace view focused on child judge inv-22 (shows Request -> LLM, Response <- LLM, and REPL in one frame)
    await page.setViewportSize({ width: 1040, height: 640 });
    await page.goto(`${baseUrl}/wire`, { waitUntil: "networkidle" });
    await page.evaluate(
      ({ s, raw }) => window.postMessage({ type: "state", state: s, rawEvents: raw, selectedNodeId: "inv-22" }, "*"),
      { s: state, raw: traceEvents }
    );
    await page.waitForSelector(".wire-turn");
    await page.screenshot({ path: path.join(outDir, "tutorial-wire-trace.png") });

    assert.deepEqual(consoleErrors, [], `Console errors: ${consoleErrors.join("; ")}`);
    assert.deepEqual(pageErrors, [], `Page errors: ${pageErrors.join("; ")}`);

    const maxDepth = Object.values(state.nodes).reduce(
      (best, node) => Math.max(best, typeof node.depth === "number" ? node.depth : 1),
      0
    );
    const manifest = {
      sourceNotebook: "examples/jaz-tutorial.jaznb",
      sourceTrace: "examples/jaz-tutorial-trace.jsonl",
      traceSha256: crypto.createHash("sha256").update(traceRaw).digest("hex"),
      eventCount: traceEvents.length,
      callCount: Object.keys(state.nodes).length,
      maxDepth,
      model: "claude-haiku-5.5",
      images: [
        "hero-banner.png",
        "tutorial-notebook.png",
        "tutorial-call-tree.png",
        "tutorial-step-inspector.png",
        "tutorial-wire-trace.png"
      ].map((name) => ({
        file: `docs/images/${name}`,
        bytes: fs.statSync(path.join(outDir, name)).size
      }))
    };
    fs.writeFileSync(path.join(outDir, "manifest.json"), JSON.stringify(manifest, null, 2) + "\n", "utf8");
    const totalKb = manifest.images.reduce((s, img) => s + img.bytes, 0) / 1024;
    console.log(`Generated 5 visuals in docs/images/ (${totalKb.toFixed(1)} KB total, ${manifest.callCount} calls, depth ${manifest.maxDepth})`);
  } finally {
    await browser.close();
    server.close();
  }
}

run().catch((err) => {
  console.error(err);
  process.exit(1);
});
