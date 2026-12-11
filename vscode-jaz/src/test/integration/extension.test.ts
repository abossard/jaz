import * as assert from "node:assert/strict";
import * as fs from "node:fs";
import * as http from "node:http";
import * as path from "node:path";
import { spawnSync } from "node:child_process";
import * as vscode from "vscode";
import type { JazExtensionApi } from "../../extension.js";
import { JazHostClient } from "../../host/jazHostClient.js";
import type { JazLogger } from "../../logging/jazLogger.js";
import { createEmptyCallGraphState, reduceTraceEvents } from "../../protocol/traceReducer.js";

suite("JAZ VS Code Extension Integration", () => {
  let api: JazExtensionApi;

  suiteSetup(async () => {
    const ext = vscode.extensions.getExtension<JazExtensionApi>("jaz.jaz-vscode");
    assert.ok(ext, "Expected jaz.jaz-vscode extension to be discovered");
    api = await ext.activate();
    assert.ok(api?.host, "Expected extension API with JazHostClient");
    await api.host.configure({ backend: "mock", model: "mock" });
  });

  suiteTeardown(() => {
    api?.host.dispose();
  });

  test("registers contributed commands, status bar, and opens Call Graph webview", async () => {
    const commands = await vscode.commands.getCommands(true);
    for (const expected of [
      "jaz.newRepl",
      "jaz.openTutorial",
      "jaz.openCallGraph",
      "jaz.openStepInspector",
      "jaz.openTraceFile",
      "jaz.exportTrace",
      "jaz.clearConversation",
      "jaz.clearTrace",
      "jaz.selectBackend",
      "jaz.cancelRun",
      "jaz.refreshVars",
      "jaz.resetVars",
      "jaz.inspectVar",
      "jaz.copyVarValue",
      "jaz.focusCallNode",
      "jaz.inspectCallNode",
      "jaz.copyInvokeId",
      "jaz.copyDebugRef",
      "jaz.restartHost"
    ]) {
      assert.ok(commands.includes(expected), `Missing command: ${expected}`);
    }
    assert.ok(
      api.getStatusBarText().includes("JAZ: mock · mock"),
      `Expected idle status bar text, got: ${api.getStatusBarText()}`
    );
    await vscode.commands.executeCommand("jaz.openCallGraph");
    await vscode.commands.executeCommand("jaz.openStepInspector");
  });

  test("starts the host from an unpacked VSIX with only dotnet and serves list_models", async () => {
    const repoVsix = path.resolve(__dirname, "../../../jaz-vscode-0.1.0.vsix");
    assert.ok(fs.existsSync(repoVsix), `Expected packaged VSIX at ${repoVsix}`);

    const unpacked = fs.mkdtempSync(path.join(process.cwd(), ".jaz-vsix-"));
    const result = spawnSync("unzip", ["-q", repoVsix, "-d", unpacked], {
      encoding: "utf8"
    });
    assert.equal(result.status, 0, result.stderr);
    assert.ok(
      fs.existsSync(path.join(unpacked, "extension", "bin", "host", "jaz.dll"))
    );

    try {
      const emptyWorkspace = fs.mkdtempSync(
        path.join(process.cwd(), ".jaz-empty-workspace-")
      );
      let client: JazHostClient | undefined;
      try {
        const environment = {
          ...process.env,
          HOME: emptyWorkspace,
          USERPROFILE: emptyWorkspace,
          PATH: path.dirname(spawnSync("which", ["dotnet"], { encoding: "utf8" }).stdout.trim())
        };
        const unexpectedJaz = spawnSync("jaz", ["--help"], {
          cwd: emptyWorkspace,
          env: environment,
          encoding: "utf8"
        });
        assert.ok(unexpectedJaz.error, "Expected PATH without a jaz command");
        client = new JazHostClient(
          path.join(unpacked, "extension"),
          quietLogger(),
          {
            environment,
            installedHostCandidates: [],
            workspaceRoots: [emptyWorkspace]
          }
        );
        const initialized = await client.ensureStarted();
        assert.equal(initialized.protocolVersion, "1.0");
        assert.equal(initialized.backend, "vscode-lm");
        assert.ok(initialized.capabilities.includes("reset_vars"));

        // Verify list_models works on lightweight VSIX host without Microsoft.Copilot.SDK.dll.
        const models = await client.listModels();
        assert.equal(models.backend, "vscode-lm");
        assert.ok(models.models.length >= 1);
      } finally {
        client?.dispose();
        fs.rmSync(emptyWorkspace, { recursive: true, force: true });
      }
    } finally {
      fs.rmSync(unpacked, { recursive: true, force: true });
    }
  });

  test("prefers verified installed NativeAOT binary over bundled bin/host/jaz.dll", () => {
    if (process.platform === "win32") {
      assert.ok(process.env.USERPROFILE, "Expected USERPROFILE on Windows");
      return;
    }

    const home = fs.mkdtempSync(path.join(process.cwd(), ".jaz-home-"));
    const extensionPath = fs.mkdtempSync(
      path.join(process.cwd(), ".jaz-extension-")
    );
    const bundledHost = path.join(extensionPath, "bin", "host", "jaz.dll");
    fs.mkdirSync(path.dirname(bundledHost), { recursive: true });
    fs.writeFileSync(bundledHost, "placeholder-managed-host");

    const installedHost = path.join(home, ".local", "bin", "jaz");
    fs.mkdirSync(path.dirname(installedHost), { recursive: true });
    fs.writeFileSync(
      installedHost,
      '#!/bin/sh\n[ "$1" = "--help" ] && echo "--serve-stdio"\n'
    );
    fs.chmodSync(installedHost, 0o700);

    try {
      const client = new JazHostClient(extensionPath, quietLogger(), {
        environment: { ...process.env, HOME: home },
        workspaceRoots: []
      });
      const spec = client.resolveLaunchSpec(
        "",
        "mock",
        "auto",
        "",
        24,
        undefined
      );
      assert.equal(spec.command, installedHost);
      assert.ok(spec.args.includes("--serve-stdio"));
      client.dispose();
    } finally {
      fs.rmSync(home, { recursive: true, force: true });
      fs.rmSync(extensionPath, { recursive: true, force: true });
    }
  });

  test("rejects a Python jaz command that lacks --serve-stdio", () => {
    const home = fs.mkdtempSync(path.join(process.cwd(), ".jaz-home-"));
    const extensionPath = fs.mkdtempSync(
      path.join(process.cwd(), ".jaz-extension-")
    );
    const fakePath = path.join(process.cwd(), ".jaz-path-");
    fs.mkdirSync(fakePath, { recursive: true });
    const fakeJaz = path.join(
      fakePath,
      process.platform === "win32" ? "jaz.cmd" : "jaz"
    );
    fs.writeFileSync(
      fakeJaz,
      process.platform === "win32"
        ? "@echo off\r\necho Python JAZ\r\n"
        : "#!/bin/sh\necho 'Python JAZ'\n"
    );
    if (process.platform !== "win32") {
      fs.chmodSync(fakeJaz, 0o700);
    }

    try {
      const client = new JazHostClient(extensionPath, quietLogger(), {
        environment: {
          ...process.env,
          HOME: home,
          USERPROFILE: home,
          PATH: fakePath
        },
        installedHostCandidates: [],
        workspaceRoots: []
      });
      assert.throws(
        () => client.resolveLaunchSpec("", "mock", "auto", "", 24, undefined),
        /does not support --serve-stdio/
      );
      client.dispose();
    } finally {
      fs.rmSync(home, { recursive: true, force: true });
      fs.rmSync(extensionPath, { recursive: true, force: true });
      fs.rmSync(fakePath, { recursive: true, force: true });
    }
  });

  test("executes multi-cell stateful notebook workflow with LINQ, ?expr, typed capture, clear_conversation, and reset_vars", async () => {
    api.clearTrace();
    await api.host.resetVars();

    const data = new vscode.NotebookData([
      new vscode.NotebookCellData(
        vscode.NotebookCellKind.Code,
        'var latencies = new List<int> { 12, 140, 28, 310 };\nvar slow = latencies.Where(ms => ms > 100).OrderBy(ms => ms).ToList();\nConsole.WriteLine("nb-linq:" + string.Join(",", slow));\nreturn slow.Sum();',
        "csharp"
      ),
      new vscode.NotebookCellData(
        vscode.NotebookCellKind.Code,
        "?slow",
        "jaz-prompt"
      ),
      new vscode.NotebookCellData(
        vscode.NotebookCellKind.Code,
        "computedSum: int <- Compute 10 + 5",
        "jaz-prompt"
      )
    ]);

    const doc = await vscode.workspace.openNotebookDocument("jaz-repl", data);
    await vscode.window.showNotebookDocument(doc);

    await vscode.commands.executeCommand("notebook.execute");

    const deadline = Date.now() + 20_000;
    while (Date.now() < deadline) {
      const done0 = doc.cellAt(0).executionSummary?.success !== undefined;
      const done1 = doc.cellAt(1).executionSummary?.success !== undefined;
      const done2 = doc.cellAt(2).executionSummary?.success !== undefined;
      if (done0 && done1 && done2) {
        break;
      }
      await new Promise((r) => setTimeout(r, 100));
    }

    assert.equal(doc.cellAt(0).executionSummary?.success, true, "C# LINQ cell should succeed");
    assert.equal(doc.cellAt(1).executionSummary?.success, true, "?expr inspect cell should succeed");
    assert.equal(doc.cellAt(2).executionSummary?.success, true, "Typed agent capture cell should succeed");

    const cell0Output = extractCellText(doc.cellAt(0));
    assert.ok(cell0Output.includes("nb-linq:140,310"), `Expected LINQ stdout, got: ${cell0Output}`);
    assert.ok(cell0Output.includes("450"), `Expected LINQ sum 450, got: ${cell0Output}`);

    const cell1Output = extractCellText(doc.cellAt(1));
    assert.ok(cell1Output.includes("140") && cell1Output.includes("310"), `Expected ?slow rendered list, got: ${cell1Output}`);

    const varsBeforeClear = await api.host.listVars();
    const mapBefore = new Map(varsBeforeClear.variables.map((v) => [v.name, v]));
    assert.equal(mapBefore.get("computedSum")?.preview, "15");
    assert.ok(mapBefore.has("latencies"));
    assert.ok(mapBefore.has("slow"));

    // clear_conversation preserves user variables and clears _.
    const cleared = await api.host.clearConversation();
    assert.equal(cleared.cleared, true);
    assert.ok(cleared.preservedVarCount >= 3);

    const underscoreAfterClear = await api.host.executeCSharp({ code: "return _;" });
    assert.equal(underscoreAfterClear.succeeded, true);
    assert.equal(underscoreAfterClear.value, "null");

    // reset_vars clears all user variables & history without restarting the host.
    const reset = await api.host.resetVars();
    assert.equal(reset.reset, true);
    assert.ok(reset.clearedVarCount >= 3);

    const varsAfterReset = await api.host.listVars();
    assert.equal(varsAfterReset.variables.length, 0, "Expected zero live variables after reset_vars");
    const historyAfterReset = await api.host.executeCSharp({ code: "return __history__.Count;" });
    assert.equal(historyAfterReset.succeeded, true);
    assert.equal(historyAfterReset.value, "0");
  });

  test("runs depth-3 gather(ainvoke), unwraps fenced responses, recovers REPL errors, and syncs Call Graph + Step Inspector", async () => {
    api.clearTrace();
    await api.host.configure({ backend: "vscode-lm", model: "fake-copilot" });

    let rootCalls = 0;
    const fakeModel: vscode.LanguageModelChat = {
      id: "fake-copilot",
      name: "Fake Copilot",
      vendor: "copilot",
      family: "gpt-5",
      version: "1.0",
      maxInputTokens: 64_000,
      countTokens: async (text) => (typeof text === "string" ? text.length : 10),
      sendRequest: async (messages) => {
        const joined = messages
          .map((m) =>
            m.content
              .map((part) => (part instanceof vscode.LanguageModelTextPart ? part.value : ""))
              .join("")
          )
          .join("\n");

        let reply: string;
        if (joined.includes("leafSeed")) {
          reply = "```csharp\nreturn leafSeed * 3;\n```";
        } else if (joined.includes("branchName")) {
          if (joined.includes("alpha")) {
            reply = "````csharp\nvar nested = await ainvoke(leafSeed: 7);\nreturn nested;\n````";
          } else {
            reply = "```csharp\nreturn 100;\n```";
          }
        } else {
          rootCalls += 1;
          if (rootCalls === 1) {
            // Trigger REPL error recovery inside a fenced markdown block.
            reply = "```csharp\nvar zero = 0;\nreturn 10 / zero;\n```";
          } else {
            reply =
              '```csharp\nvar res = await gather(ainvoke(branchName: "alpha"), ainvoke(branchName: "beta"));\nreturn (int)res[0] + (int)res[1];\n```';
          }
        }

        async function* textStream(): AsyncIterable<string> {
          yield reply;
        }
        async function* partStream(): AsyncIterable<vscode.LanguageModelTextPart> {
          yield new vscode.LanguageModelTextPart(reply);
        }
        return { text: textStream(), stream: partStream() };
      }
    };

    try {
      const result = await api.host.invokeAgent(
        { prompt: "Run depth-3 gather with fenced markdown and error recovery" },
        undefined,
        fakeModel
      );
      assert.equal(result.outcome, "completed");
      assert.equal(result.value, "121");

      const state = api.getCallGraphState();
      const rootId = result.invokeId;
      assert.ok(rootId, "Expected root invokeId");
      const rootNode = state.nodes[rootId];
      assert.ok(rootNode, "Expected root node in CallGraphState");
      assert.equal(state.summary.maxDepth, 3, "Expected depth-3 call hierarchy");
      assert.equal(rootNode.steps.length, 2, "Expected 2 steps on root (error + recovery)");
      assert.ok(
        rootNode.steps[0]?.replException?.includes("DivideByZeroException"),
        `Expected DivideByZeroException on step 0, got: ${rootNode.steps[0]?.replException}`
      );
      assert.equal(rootNode.childIds.length, 2, "Expected 2 parallel gather children");
      assert.ok(api.getRawEvents().length > 0, "Expected raw trace events to be retained");
      assert.ok(
        api.getRawEvents().every((event) => Boolean(event.sessionId)),
        "Expected every live event to include a session ID"
      );
      assert.ok(rootNode.invokeId === rootId, "Expected node invoke ID to be preserved");
      assert.equal(rootNode.requestId, result.requestId, "Expected node request ID to be preserved");

      const depth3Node = Object.values(state.nodes).find((n) => n.depth === 3);
      assert.ok(depth3Node, "Expected depth-3 leaf node");
      assert.equal(depth3Node.returnValue, "21");

      // Synchronize selection across Call Graph and Step Inspector via API and command.
      api.selectCallNode(depth3Node.id, true);
      assert.equal(api.getSelectedNodeId(), depth3Node.id);

      await vscode.commands.executeCommand("jaz.inspectCallNode", rootId);
      assert.equal(api.getSelectedNodeId(), rootId);

      await vscode.commands.executeCommand("jaz.copyInvokeId", rootId);
      assert.equal(await vscode.env.clipboard.readText(), rootId);
      await vscode.commands.executeCommand("jaz.copyDebugRef", rootId);
      const reference = JSON.parse(await vscode.env.clipboard.readText()) as Record<string, unknown>;
      assert.equal(reference.sessionId, state.sessionId);
      assert.equal(reference.requestId, result.requestId);
      assert.equal(reference.invokeId, rootId);
      assert.ok("durationMs" in reference);
    } finally {
      await api.host.configure({ backend: "mock", model: "mock" });
    }
  });

  test("connects to a live local Foundry HTTP server with HTTP 429 retry and usage tokens", async () => {
    api.clearTrace();
    let requestCount = 0;
    const seenApiKeys: string[] = [];

    const foundryServer = http.createServer((req, res) => {
      let body = "";
      req.on("data", (chunk) => {
        body += chunk;
      });
      req.on("end", () => {
        requestCount += 1;
        const headerKey = req.headers["api-key"];
        if (typeof headerKey === "string") {
          seenApiKeys.push(headerKey);
        }

        if (requestCount === 1) {
          res.writeHead(429, {
            "Content-Type": "application/json",
            "Retry-After": "0"
          });
          res.end(JSON.stringify({ error: { message: "Rate limit exceeded", type: "rate_limit_error" } }));
          return;
        }

        res.writeHead(200, { "Content-Type": "application/json" });
        res.end(
          JSON.stringify({
            id: "chatcmpl-local-foundry",
            object: "chat.completion",
            model: "gpt-5-mini",
            choices: [
              {
                index: 0,
                message: {
                  role: "assistant",
                  content: "return 6 * 7;"
                },
                finish_reason: "stop"
              }
            ],
            usage: {
              prompt_tokens: 120,
              completion_tokens: 35,
              total_tokens: 155
            }
          })
        );
      });
    });

    await new Promise<void>((resolve) => foundryServer.listen(0, "127.0.0.1", () => resolve()));
    const address = foundryServer.address();
    assert.ok(address && typeof address === "object");
    const endpoint = `http://127.0.0.1:${address.port}/openai/v1`;

    try {
      await api.host.configure({
        backend: "foundry",
        endpoint,
        model: "gpt-5-mini",
        apiKey: "local-foundry-test-key-9876"
      });

      const result = await api.host.invokeAgent({
        prompt: "Compute 6 * 7 over local Foundry",
        target: "foundryAnswer",
        returnType: "int"
      });

      assert.equal(result.outcome, "completed");
      assert.equal(result.value, "42");
      assert.equal(requestCount, 2, "Expected HTTP 429 followed by retry success");
      assert.equal(result.promptTokens, 120);
      assert.equal(result.completionTokens, 35);
      assert.ok(seenApiKeys.includes("local-foundry-test-key-9876"));

      const state = api.getCallGraphState();
      assert.ok(state.summary.retryCount >= 1, "Expected retry event recorded in CallGraphState");
      assert.equal(state.summary.totalPromptTokens, 120);
      assert.equal(state.summary.totalCompletionTokens, 35);
    } finally {
      foundryServer.close();
      await api.host.configure({ backend: "mock", model: "mock" });
    }
  });

  test("replays .jsonl and ATIF v1.7 traces via load_trace into CallGraphState", async () => {
    const scratchDir = fs.mkdtempSync(path.join(process.cwd(), ".jaz-trace-"));
    const jsonlPath = path.join(scratchDir, "sample.jsonl");
    const atifPath = path.join(scratchDir, "sample.atif.json");

    const jsonlContent = [
      JSON.stringify({ type: "session", sessionId: "sess-jsonl-1", time: "2026-12-10T09:00:00.000Z" }),
      JSON.stringify({ type: "invoke", invokeId: "j-root", depth: 1, prompt: "Root task", model: "gpt-5-mini", time: "2026-12-10T09:00:00.100Z" }),
      JSON.stringify({ type: "step", invokeId: "j-root", iteration: 0, code: "return await ainvoke();", modelResponse: "return await ainvoke();", output: "", model: "gpt-5-mini", promptTokens: 40, completionTokens: 12, time: "2026-12-10T09:00:00.200Z" }),
      JSON.stringify({ type: "invoke", invokeId: "j-child", parentInvokeId: "j-root", depth: 2, prompt: "Child task", model: "gpt-5-mini", time: "2026-12-10T09:00:00.250Z" }),
      JSON.stringify({ type: "invoke_end", invokeId: "j-child", outcome: "completed", value: "99", durationSeconds: 0.15, time: "2026-12-10T09:00:00.400Z" }),
      JSON.stringify({ type: "invoke_end", invokeId: "j-root", outcome: "completed", value: "99", durationSeconds: 0.45, time: "2026-12-10T09:00:00.550Z" })
    ].join("\n") + "\n";

    const atifContent = JSON.stringify({
      schema_version: "ATIF-v1.7",
      trajectory_id: "atif-root",
      agent: { name: "jaz", version: "1.0", model_name: "claude-sonnet-4.5" },
      steps: [
        { step_id: 1, timestamp: "2026-12-10T09:05:00.000Z", source: "user", message: "Analyze trace", llm_call_count: 0 },
        { step_id: 2, timestamp: "2026-12-10T09:05:00.400Z", source: "agent", message: "return await ainvoke(part: 1);", llm_call_count: 1, metrics: { prompt_tokens: 80, completion_tokens: 20, cached_tokens: 10, cost_usd: 0.002 } }
      ],
      final_metrics: { total_prompt_tokens: 80, total_completion_tokens: 20, total_cached_tokens: 10, total_cost_usd: 0.002, total_steps: 1 },
      subagent_trajectories: [
        {
          schema_version: "ATIF-v1.7",
          trajectory_id: "atif-child",
          agent: { name: "jaz", version: "1.0", model_name: "gpt-5-mini" },
          steps: [
            { step_id: 1, timestamp: "2026-12-10T09:05:00.500Z", source: "user", message: "part=1", llm_call_count: 0 },
            { step_id: 2, timestamp: "2026-12-10T09:05:00.700Z", source: "agent", message: "return 77;", llm_call_count: 1, metrics: { prompt_tokens: 30, completion_tokens: 10, cached_tokens: 0, cost_usd: 0.001 } }
          ],
          final_metrics: { total_prompt_tokens: 30, total_completion_tokens: 10, total_cached_tokens: 0, total_cost_usd: 0.001, total_steps: 1 },
          extra: { depth: 2, parent_repl_iteration: 0, outcome: { type: "completed", result: "77" } }
        }
      ],
      extra: { depth: 1, outcome: { type: "completed", result: "77" } }
    });

    fs.writeFileSync(jsonlPath, jsonlContent, "utf8");
    fs.writeFileSync(atifPath, atifContent, "utf8");

    try {
      const loadedJsonl = await api.host.loadTrace(jsonlPath);
      assert.equal(loadedJsonl.format, "jsonl");
      const jsonlState = reduceTraceEvents(createEmptyCallGraphState("sample.jsonl"), loadedJsonl.events, "sample.jsonl");
      assert.equal(jsonlState.summary.totalNodes, 2);
      assert.equal(jsonlState.summary.maxDepth, 2);
      assert.equal(jsonlState.nodes["j-child"]?.parentId, "j-root");
      assert.equal(jsonlState.nodes["j-root"]?.returnValue, "99");

      const loadedAtif = await api.host.loadTrace(atifPath);
      assert.equal(loadedAtif.format, "atif-v1.7");
      const atifState = reduceTraceEvents(createEmptyCallGraphState("sample.atif.json"), loadedAtif.events, "sample.atif.json");
      assert.equal(atifState.summary.totalNodes, 2);
      assert.equal(atifState.summary.maxDepth, 2);
      assert.equal(atifState.nodes["atif-child"]?.parentId, "atif-root");
      assert.equal(atifState.nodes["atif-root"]?.returnValue, "77");

      // Also verify in-memory drag-and-drop content loading.
      const droppedAtif = await api.host.loadTraceContent("dropped.json", atifContent);
      assert.equal(droppedAtif.format, "atif-v1.7");
      assert.ok(droppedAtif.events.length > 0);
    } finally {
      fs.rmSync(scratchDir, { recursive: true, force: true });
    }
  });

  test("keeps each concurrent invocation bound to its scoped chat model", async () => {
    await api.host.configure({ backend: "vscode-lm", model: "auto" });

    let releaseFirstTurn: (() => void) | undefined;
    const firstTurnGate = new Promise<void>((resolve) => {
      releaseFirstTurn = resolve;
    });
    let observeFirstTurn: (() => void) | undefined;
    const firstTurnStarted = new Promise<void>((resolve) => {
      observeFirstTurn = resolve;
    });
    let modelACalls = 0;
    let modelBCalls = 0;

    const modelA: vscode.LanguageModelChat = {
      id: "scoped-model-a",
      name: "Scoped Model A",
      vendor: "copilot",
      family: "scoped-a",
      version: "1.0",
      maxInputTokens: 64_000,
      countTokens: async () => 10,
      sendRequest: async () => {
        const turn = ++modelACalls;
        if (turn === 1) {
          observeFirstTurn?.();
          await firstTurnGate;
        }
        const reply = turn === 1
          ? 'Console.WriteLine("continue-model-a");'
          : 'return "model-A";';
        async function* textStream(): AsyncIterable<string> {
          yield reply;
        }
        async function* partStream(): AsyncIterable<vscode.LanguageModelTextPart> {
          yield new vscode.LanguageModelTextPart(reply);
        }
        return { text: textStream(), stream: partStream() };
      }
    };
    const modelB: vscode.LanguageModelChat = {
      id: "scoped-model-b",
      name: "Scoped Model B",
      vendor: "copilot",
      family: "scoped-b",
      version: "1.0",
      maxInputTokens: 64_000,
      countTokens: async () => 10,
      sendRequest: async () => {
        modelBCalls++;
        const reply = 'return "model-B";';
        async function* textStream(): AsyncIterable<string> {
          yield reply;
        }
        async function* partStream(): AsyncIterable<vscode.LanguageModelTextPart> {
          yield new vscode.LanguageModelTextPart(reply);
        }
        return { text: textStream(), stream: partStream() };
      }
    };

    try {
      const invocationA = api.host.invokeAgent(
        { prompt: "Use model A for two turns" },
        undefined,
        modelA
      );
      await firstTurnStarted;

      const invocationB = api.host.invokeAgent(
        { prompt: "Use model B once" },
        undefined,
        modelB
      );
      releaseFirstTurn?.();

      const [resultA, resultB] = await Promise.all([invocationA, invocationB]);
      assert.equal(resultA.outcome, "completed");
      assert.equal(resultA.value, "model-A");
      assert.equal(resultB.outcome, "completed");
      assert.equal(resultB.value, "model-B");
      assert.equal(modelACalls, 2);
      assert.equal(modelBCalls, 1);
    } finally {
      releaseFirstTurn?.();
      await api.host.configure({ backend: "mock", model: "mock" });
    }
  });

  test("cancels an in-flight agent invocation non-destructively via jaz.cancelRun and updates Status Bar", async () => {
    await api.host.configure({ backend: "vscode-lm", model: "slow-model" });
    let requestObserved = false;

    const slowModel: vscode.LanguageModelChat = {
      id: "slow-model",
      name: "Slow Model",
      vendor: "copilot",
      family: "gpt-5",
      version: "1.0",
      maxInputTokens: 64_000,
      countTokens: async () => 10,
      sendRequest: async (_messages, _options, token) => {
        requestObserved = true;
        await new Promise<void>((_resolve, reject) => {
          const timer = setTimeout(() => reject(new Error("timed out waiting for cancel")), 15_000);
          token?.onCancellationRequested(() => {
            clearTimeout(timer);
            reject(new Error("cancelled by token"));
          });
        });
        throw new Error("unreachable");
      }
    };

    try {
      const pending = api.host.invokeAgent(
        { prompt: "Wait forever" },
        undefined,
        slowModel
      );
      const waitDeadline = Date.now() + 5000;
      while (!requestObserved && Date.now() < waitDeadline) {
        await new Promise((r) => setTimeout(r, 50));
      }
      assert.ok(requestObserved, "Expected slow model request to start");
      assert.ok(
        api.getStatusBarText().includes("Running"),
        `Expected Running status bar while executing, got: ${api.getStatusBarText()}`
      );

      await vscode.commands.executeCommand("jaz.cancelRun");
      const result = await pending;
      assert.equal(result.outcome, "cancelled");
      assert.ok(
        api.getStatusBarText().includes("JAZ: vscode-lm"),
        `Expected idle status bar after cancel, got: ${api.getStatusBarText()}`
      );

      // Verify host stays alive non-destructively after cancel.
      const alive = await api.host.executeCSharp({ code: "return 7 * 6;" });
      assert.equal(alive.succeeded, true);
      assert.equal(alive.value, "42");
    } finally {
      await api.host.configure({ backend: "mock", model: "mock" });
    }
  });
});

function extractCellText(cell: vscode.NotebookCell): string {
  return cell.outputs
    .flatMap((o) => o.items)
    .map((item) => Buffer.from(item.data).toString("utf8"))
    .join("\n");
}

function quietLogger(): JazLogger {
  return {
    info: () => {},
    warn: () => {},
    error: () => {},
    debug: () => {},
    setSecrets: () => {},
    logTraceEvent: () => {},
    show: () => {},
    dispose: () => {}
  } as unknown as JazLogger;
}
