export function buildRealisticTraceState() {
  const nodes = {
    "root-01": {
      id: "root-01",
      kind: "invoke",
      requestId: "req-demo-1",
      childIds: ["sub-arch", "sub-perf", "sub-sec"],
      depth: 1,
      status: "completed",
      label: "report <- Audit .NET 11 JAZ runtime for bottlenecks",
      prompt: "Audit the .NET 11 JAZ runtime across architecture, performance, and security in parallel, then synthesize a final recommendation.",
      model: "claude-sonnet-4.5",
      target: "report",
      returnType: "string",
      returnValue: "Found 3 key findings: fsync per record in SessionLog, cyclic ValueRenderer recursion, and missing cancel propagation.",
      startedAt: "2026-12-10T08:00:00.000Z",
      endedAt: "2026-12-10T08:00:04.820Z",
      durationMs: 4820,
      promptTokens: 1840,
      completionTokens: 412,
      cachedTokens: 600,
      costUsd: 0.0142,
      retryCount: 1,
      errorCount: 1,
      order: 0,
      steps: [
        {
          iteration: 0,
          model: "claude-sonnet-4.5",
          llmStatus: "completed",
          llmDurationMs: 420,
          promptTokens: 400,
          completionTokens: 90,
          cachedTokens: 0,
          costUsd: 0.0022,
          messages: [
            { role: "system", content: "<response_format>Return valid C# code only.</response_format>", provenance: "system" },
            { role: "user", content: "<prompt type=\"string\">Audit the .NET 11 JAZ runtime across architecture, performance, and security in parallel.</prompt>", provenance: "caller" }
          ],
          responseText: "Console.WriteLine(\"Starting 3-branch audit\");",
          retries: [],
          replStatus: "completed",
          replDurationMs: 6,
          code: "Console.WriteLine(\"Starting 3-branch audit\");",
          stdout: "Starting 3-branch audit"
        },
        {
          iteration: 1,
          model: "claude-sonnet-4.5",
          llmStatus: "completed",
          llmDurationMs: 1180,
          promptTokens: 520,
          completionTokens: 108,
          cachedTokens: 0,
          costUsd: 0.0046,
          messages: [
            { role: "user", content: "Observation: Starting 3-branch audit", provenance: "observation" }
          ],
          responseText: "var tasks = await gather(\n  ainvoke(topic: \"architecture\"),\n  ainvoke(topic: \"performance\"),\n  ainvoke(topic: \"security\")\n);\nConsole.WriteLine(tasks.Count);",
          retries: [
            {
              attempt: 2,
              delayMs: 350,
              failureKind: "RateLimit",
              exception: "RateLimitException: HTTP 429 retry-after 350ms",
              timestampUtc: "2026-12-10T08:00:00.420Z"
            }
          ],
          replStatus: "failed",
          replDurationMs: 18,
          code: "var tasks = await gather(\n  ainvoke(topic: \"architecture\"),\n  ainvoke(topic: \"performance\"),\n  ainvoke(topic: \"security\")\n);\nConsole.WriteLine(tasks.Count);",
          stdout: "CSharpSyntaxException: Expected ';' before recovery retry in step 3\n",
          replException: "CSharpSyntaxException: Expected ';' before recovery retry in step 3"
        },
        {
          iteration: 2,
          model: "claude-sonnet-4.5",
          llmStatus: "completed",
          llmDurationMs: 980,
          promptTokens: 920,
          completionTokens: 214,
          cachedTokens: 600,
          costUsd: 0.0074,
          messages: [
            { role: "user", content: "Observation: CSharpSyntaxException recovered. Emitting clean gather call.", provenance: "observation" }
          ],
          responseText: "var results = await gather(\n  ainvoke(topic: \"architecture\"),\n  ainvoke(topic: \"performance\"),\n  ainvoke(topic: \"security\")\n);\nreturn string.Join(\" | \", results);",
          retries: [],
          replStatus: "completed",
          replDurationMs: 2642,
          code: "var results = await gather(\n  ainvoke(topic: \"architecture\"),\n  ainvoke(topic: \"performance\"),\n  ainvoke(topic: \"security\")\n);\nreturn string.Join(\" | \", results);",
          stdout: "Completed 3 parallel branches.",
          replReturnValue: "Found 3 key findings: fsync per record in SessionLog, cyclic ValueRenderer recursion, and missing cancel propagation."
        }
      ]
    },
    "sub-arch": {
      id: "sub-arch",
      kind: "invoke",
      requestId: "req-demo-1",
      parentId: "root-01",
      parentReplIteration: 1,
      childIds: ["leaf-hooks"],
      depth: 2,
      status: "completed",
      label: "topic=architecture",
      prompt: "Inspect Jaz.Core HookDispatcher and AgentLoop module depth.",
      model: "gpt-5-mini",
      returnValue: "Deep HookDispatcher & AgentLoop boundaries are clean.",
      startedAt: "2026-12-10T08:00:02.180Z",
      endedAt: "2026-12-10T08:00:03.610Z",
      durationMs: 1430,
      promptTokens: 620,
      completionTokens: 144,
      cachedTokens: 200,
      costUsd: 0.0029,
      retryCount: 0,
      errorCount: 0,
      order: 1,
      steps: [
        {
          iteration: 0,
          model: "gpt-5-mini",
          llmStatus: "completed",
          llmDurationMs: 540,
          promptTokens: 620,
          completionTokens: 144,
          cachedTokens: 200,
          costUsd: 0.0029,
          messages: [{ role: "user", content: "topic=architecture", provenance: "caller" }],
          responseText: "var hooks = await ainvoke(component: \"HookDispatcher\");\nreturn hooks;",
          retries: [],
          replStatus: "completed",
          replDurationMs: 890,
          code: "var hooks = await ainvoke(component: \"HookDispatcher\");\nreturn hooks;",
          stdout: "Delegated HookDispatcher inspection."
        }
      ]
    },
    "leaf-hooks": {
      id: "leaf-hooks",
      kind: "invoke",
      requestId: "req-demo-1",
      parentId: "sub-arch",
      parentReplIteration: 0,
      childIds: [],
      depth: 3,
      status: "completed",
      label: "component=HookDispatcher",
      prompt: "Verify ambient vs local hook propagation across gather.",
      model: "gpt-5-mini",
      returnValue: "Ambient hooks propagate via AsyncLocal<HookContext>.",
      startedAt: "2026-12-10T08:00:02.720Z",
      endedAt: "2026-12-10T08:00:03.590Z",
      durationMs: 870,
      promptTokens: 310,
      completionTokens: 82,
      cachedTokens: 120,
      costUsd: 0.0014,
      retryCount: 0,
      errorCount: 0,
      order: 2,
      steps: [
        {
          iteration: 0,
          model: "gpt-5-mini",
          llmStatus: "completed",
          llmDurationMs: 490,
          promptTokens: 310,
          completionTokens: 82,
          cachedTokens: 120,
          costUsd: 0.0014,
          messages: [{ role: "user", content: "component=HookDispatcher", provenance: "caller" }],
          responseText: "return \"Ambient hooks propagate via AsyncLocal<HookContext>.\";",
          retries: [],
          replStatus: "completed",
          replDurationMs: 8,
          code: "return \"Ambient hooks propagate via AsyncLocal<HookContext>.\";",
          replReturnValue: "Ambient hooks propagate via AsyncLocal<HookContext>."
        }
      ]
    },
    "sub-perf": {
      id: "sub-perf",
      kind: "invoke",
      requestId: "req-demo-1",
      parentId: "root-01",
      parentReplIteration: 1,
      childIds: ["leaf-fsync", "leaf-cycles"],
      depth: 2,
      status: "completed",
      label: "topic=performance",
      prompt: "Profile SessionLog fsync stalls and ValueRenderer recursion.",
      model: "gpt-5-mini",
      returnValue: "fsync per record stalls 64x; cyclic lists overflow stack.",
      startedAt: "2026-12-10T08:00:02.190Z",
      endedAt: "2026-12-10T08:00:04.410Z",
      durationMs: 2220,
      promptTokens: 780,
      completionTokens: 190,
      cachedTokens: 180,
      costUsd: 0.0038,
      retryCount: 1,
      errorCount: 0,
      order: 3,
      steps: [
        {
          iteration: 0,
          model: "gpt-5-mini",
          llmStatus: "completed",
          llmDurationMs: 740,
          promptTokens: 780,
          completionTokens: 190,
          cachedTokens: 180,
          costUsd: 0.0038,
          messages: [{ role: "user", content: "topic=performance", provenance: "caller" }],
          responseText: "var p = await gather(ainvoke(check: \"fsync\"), ainvoke(check: \"cycles\")); return string.Join(\"; \", p);",
          retries: [
            {
              attempt: 2,
              delayMs: 220,
              failureKind: "Timeout",
              exception: "ApiTimeoutException: Upstream latency spike",
              timestampUtc: "2026-12-10T08:00:02.500Z"
            }
          ],
          replStatus: "completed",
          replDurationMs: 1480,
          code: "var p = await gather(ainvoke(check: \"fsync\"), ainvoke(check: \"cycles\")); return string.Join(\"; \", p);"
        }
      ]
    },
    "leaf-fsync": {
      id: "leaf-fsync",
      kind: "invoke",
      requestId: "req-demo-1",
      parentId: "sub-perf",
      parentReplIteration: 0,
      childIds: [],
      depth: 3,
      status: "completed",
      label: "check=fsync",
      prompt: "Measure Flush(flushToDisk: true) overhead.",
      model: "gpt-5-mini",
      returnValue: "14.2s vs 0.04s without fsync.",
      startedAt: "2026-12-10T08:00:02.950Z",
      endedAt: "2026-12-10T08:00:03.900Z",
      durationMs: 950,
      promptTokens: 290,
      completionTokens: 70,
      cachedTokens: 90,
      costUsd: 0.0012,
      retryCount: 0,
      errorCount: 0,
      order: 4,
      steps: [
        {
          iteration: 0,
          model: "gpt-5-mini",
          llmStatus: "completed",
          llmDurationMs: 410,
          promptTokens: 290,
          completionTokens: 70,
          cachedTokens: 90,
          costUsd: 0.0012,
          messages: [],
          responseText: "return \"14.2s vs 0.04s without fsync.\";",
          retries: [],
          replStatus: "completed",
          replDurationMs: 5,
          code: "return \"14.2s vs 0.04s without fsync.\";"
        }
      ]
    },
    "leaf-cycles": {
      id: "leaf-cycles",
      kind: "invoke",
      requestId: "req-demo-1",
      parentId: "sub-perf",
      parentReplIteration: 0,
      childIds: [],
      depth: 3,
      status: "failed",
      label: "check=cycles",
      prompt: "Verify cyclic collection guard in ValueRenderer.",
      model: "gpt-5-mini",
      exception: "InputRenderException: Cyclic list probe triggered guard check",
      startedAt: "2026-12-10T08:00:02.960Z",
      endedAt: "2026-12-10T08:00:03.780Z",
      durationMs: 820,
      promptTokens: 260,
      completionTokens: 64,
      cachedTokens: 0,
      costUsd: 0.0011,
      retryCount: 0,
      errorCount: 1,
      order: 5,
      steps: [
        {
          iteration: 0,
          model: "gpt-5-mini",
          llmStatus: "completed",
          llmDurationMs: 180,
          promptTokens: 120,
          completionTokens: 28,
          cachedTokens: 0,
          costUsd: 0.0004,
          messages: [{ role: "user", content: "Prepare cyclic list probe.", provenance: "caller" }],
          responseText: "Console.WriteLine(\"Preparing cyclic list probe\");",
          retries: [],
          replStatus: "completed",
          replDurationMs: 4,
          code: "Console.WriteLine(\"Preparing cyclic list probe\");",
          stdout: "Preparing cyclic list probe"
        },
        {
          iteration: 1,
          model: "gpt-5-mini",
          llmStatus: "completed",
          llmDurationMs: 390,
          promptTokens: 140,
          completionTokens: 36,
          cachedTokens: 0,
          costUsd: 0.0007,
          messages: [{ role: "user", content: "Run cyclic probe.", provenance: "observation" }],
          responseText: "var l = new List<object>(); l.Add(l); throw new InvalidOperationException(\"cycle detected\");",
          retries: [],
          replStatus: "failed",
          replDurationMs: 14,
          code: "var l = new List<object>(); l.Add(l); throw new InvalidOperationException(\"cycle detected\");",
          stdout: "InvalidOperationException: cycle detected\n",
          replException: "InvalidOperationException: cycle detected"
        }
      ]
    },
    "sub-sec": {
      id: "sub-sec",
      kind: "invoke",
      requestId: "req-demo-1",
      parentId: "root-01",
      parentReplIteration: 1,
      childIds: [],
      depth: 2,
      status: "completed",
      label: "topic=security",
      prompt: "Audit secret redaction and CSP lockdown.",
      model: "gpt-5-mini",
      returnValue: "Bearer tokens and API keys redacted; CSP default-src none.",
      startedAt: "2026-12-10T08:00:02.200Z",
      endedAt: "2026-12-10T08:00:03.110Z",
      durationMs: 910,
      promptTokens: 410,
      completionTokens: 105,
      cachedTokens: 100,
      costUsd: 0.0018,
      retryCount: 0,
      errorCount: 0,
      order: 6,
      steps: [
        {
          iteration: 0,
          model: "gpt-5-mini",
          llmStatus: "completed",
          llmDurationMs: 420,
          promptTokens: 410,
          completionTokens: 105,
          cachedTokens: 100,
          costUsd: 0.0018,
          messages: [],
          responseText: "return \"Bearer tokens and API keys redacted; CSP default-src none.\";",
          retries: [],
          replStatus: "completed",
          replDurationMs: 9,
          code: "return \"Bearer tokens and API keys redacted; CSP default-src none.\";"
        }
      ]
    },
    "repl-u1": {
      id: "repl-u1",
      kind: "repl_user",
      requestId: "req-user-1",
      childIds: [],
      depth: 1,
      status: "completed",
      label: "var baseline = new[] { 14.2, 0.04 };",
      code: "var baseline = new[] { 14.2, 0.04 };\nConsole.WriteLine($\"Speedup: {baseline[0] / baseline[1]:0}x\");\nreturn baseline[0] / baseline[1];",
      stdout: "Speedup: 355x\n",
      returnValue: "355",
      startedAt: "2026-12-10T08:00:05.000Z",
      endedAt: "2026-12-10T08:00:05.008Z",
      durationMs: 8,
      promptTokens: 0,
      completionTokens: 0,
      cachedTokens: 0,
      costUsd: 0,
      retryCount: 0,
      errorCount: 0,
      order: 7,
      steps: []
    }
  };

  for (const node of Object.values(nodes)) {
    node.invokeId = node.id;
    node.parentInvokeId = node.parentId;
  }

  return {
    sessionId: "session-demo-audit",
    nodes,
    rootIds: ["root-01", "repl-u1"],
    edges: [
      { id: "root-01->sub-arch", fromId: "root-01", toId: "sub-arch", iteration: 1, parallelGroupSize: 3 },
      { id: "root-01->sub-perf", fromId: "root-01", toId: "sub-perf", iteration: 1, parallelGroupSize: 3 },
      { id: "root-01->sub-sec", fromId: "root-01", toId: "sub-sec", iteration: 1, parallelGroupSize: 3 },
      { id: "sub-arch->leaf-hooks", fromId: "sub-arch", toId: "leaf-hooks", iteration: 0, parallelGroupSize: 1 },
      { id: "sub-perf->leaf-fsync", fromId: "sub-perf", toId: "leaf-fsync", iteration: 0, parallelGroupSize: 2 },
      { id: "sub-perf->leaf-cycles", fromId: "sub-perf", toId: "leaf-cycles", iteration: 0, parallelGroupSize: 2 }
    ],
    summary: {
      totalNodes: 8,
      rootCount: 2,
      maxDepth: 3,
      runningCount: 0,
      errorCount: 2,
      retryCount: 2,
      totalSteps: 10,
      totalPromptTokens: 4510,
      totalCompletionTokens: 1067,
      totalCachedTokens: 1290,
      totalCostUsd: 0.0264,
      totalDurationMs: 4828,
      sourceLabel: "demo-audit.atif.json (atif-v1.7)"
    },
    selectedNodeId: "root-01",
    lastSeq: 64
  };
}

export function build120NodeStressState() {
  const nodes = {};
  const edges = [];
  const total = 120;

  // Build balanced tree: 1 root -> 4 branches -> 16 level-3 -> 99 level-4 leaves (total 120).
  for (let i = 0; i < total; i++) {
    const id = `stress-${String(i).padStart(3, "0")}`;
    let parentId;
    let depth = 1;
    if (i >= 1 && i <= 4) {
      parentId = "stress-000";
      depth = 2;
    } else if (i >= 5 && i <= 20) {
      parentId = `stress-${String(1 + Math.floor((i - 5) / 4)).padStart(3, "0")}`;
      depth = 3;
    } else if (i >= 21) {
      parentId = `stress-${String(5 + ((i - 21) % 16)).padStart(3, "0")}`;
      depth = 4;
    }

    const isError = i % 29 === 0 && i > 0;
    const isRetry = i % 17 === 0 && i > 0;
    nodes[id] = {
      id,
      kind: "invoke",
      requestId: "req-stress",
      parentId,
      parentReplIteration: parentId ? 0 : undefined,
      childIds: [],
      depth,
      status: isError ? "failed" : "completed",
      label: i === 0 ? "Root Coordinator (120-node stress)" : `Worker #${i} (d${depth})`,
      prompt: `Execute shard ${i}`,
      model: depth <= 2 ? "claude-sonnet-4.5" : "gpt-5-mini",
      returnValue: isError ? undefined : `shard-${i}-ok`,
      exception: isError ? `TimeoutException: shard ${i} exceeded budget` : undefined,
      startedAt: "2026-12-10T08:10:00.000Z",
      endedAt: "2026-12-10T08:10:01.200Z",
      durationMs: 120 + (i % 7) * 85,
      promptTokens: 180 + (i % 5) * 40,
      completionTokens: 45 + (i % 4) * 15,
      cachedTokens: 60,
      costUsd: 0.0008,
      retryCount: isRetry ? 1 : 0,
      errorCount: isError ? 1 : 0,
      order: i,
      steps: [
        {
          iteration: 0,
          model: depth <= 2 ? "claude-sonnet-4.5" : "gpt-5-mini",
          llmStatus: "completed",
          llmDurationMs: 80 + (i % 6) * 20,
          promptTokens: 180,
          completionTokens: 45,
          cachedTokens: 60,
          costUsd: 0.0008,
          messages: [],
          responseText: `return "shard-${i}-ok";`,
          retries: isRetry
            ? [{ attempt: 2, delayMs: 150, failureKind: "RateLimit", timestampUtc: "2026-12-10T08:10:00.200Z" }]
            : [],
          replStatus: isError ? "failed" : "completed",
          replDurationMs: 15,
          code: `return "shard-${i}-ok";`,
          replException: isError ? `TimeoutException: shard ${i}` : undefined
        }
      ]
    };
  }

  for (const node of Object.values(nodes)) {
    node.invokeId = node.id;
    node.parentInvokeId = node.parentId;
    if (node.parentId && nodes[node.parentId]) {
      nodes[node.parentId].childIds.push(node.id);
    }
  }

  for (const parent of Object.values(nodes)) {
    const groupSize = parent.childIds.length;
    for (const childId of parent.childIds) {
      edges.push({
        id: `${parent.id}->${childId}`,
        fromId: parent.id,
        toId: childId,
        iteration: 0,
        parallelGroupSize: groupSize
      });
    }
  }

  return {
    sessionId: "session-stress-120",
    nodes,
    rootIds: ["stress-000"],
    edges,
    summary: {
      totalNodes: total,
      rootCount: 1,
      maxDepth: 4,
      runningCount: 0,
      errorCount: Object.values(nodes).filter((n) => n.errorCount > 0).length,
      retryCount: Object.values(nodes).filter((n) => n.retryCount > 0).length,
      totalSteps: total,
      totalPromptTokens: total * 220,
      totalCompletionTokens: total * 60,
      totalCachedTokens: total * 60,
      totalCostUsd: total * 0.0008,
      totalDurationMs: 6420,
      sourceLabel: "stress-120-nodes.jsonl (jsonl)"
    },
    selectedNodeId: "stress-000",
    lastSeq: 480
  };
}

export function buildRealisticRawEvents() {
  const graph = buildRealisticTraceState();
  const events = [];
  let seq = 0;
  const timestampUtc = "2026-12-10T08:00:00.000Z";

  for (const node of Object.values(graph.nodes)) {
    events.push({
      type: "event",
      seq: ++seq,
      sessionId: graph.sessionId,
      requestId: node.requestId,
      invokeId: node.id,
      parentInvokeId: node.parentId,
      depth: node.depth,
      span: "invoke",
      stage: "enter",
      timestampUtc: node.startedAt,
      elapsedMs: 0,
      model: node.model,
      prompt: node.prompt,
      target: node.target,
      returnType: node.returnType
    });

    for (const step of node.steps) {
      events.push({
        type: "event",
        seq: ++seq,
        sessionId: graph.sessionId,
        requestId: node.requestId,
        invokeId: node.id,
        parentInvokeId: node.parentId,
        depth: node.depth,
        iteration: step.iteration,
        span: "llm_query",
        stage: "send",
        timestampUtc: node.startedAt,
        elapsedMs: 0,
        model: step.model,
        messages: step.messages
      });
      for (const retry of step.retries) {
        events.push({
          type: "event",
          seq: ++seq,
          sessionId: graph.sessionId,
          requestId: node.requestId,
          invokeId: node.id,
          parentInvokeId: node.parentId,
          depth: node.depth,
          iteration: step.iteration,
          span: "llm_query",
          stage: "retry",
          timestampUtc: retry.timestampUtc,
          elapsedMs: retry.delayMs,
          model: step.model,
          retryAttempt: retry.attempt,
          retryDelayMs: retry.delayMs,
          failureKind: retry.failureKind,
          exception: retry.exception
        });
      }
      events.push({
        type: "event",
        seq: ++seq,
        sessionId: graph.sessionId,
        requestId: node.requestId,
        invokeId: node.id,
        parentInvokeId: node.parentId,
        depth: node.depth,
        iteration: step.iteration,
        span: "llm_query",
        stage: "complete",
        timestampUtc: node.startedAt,
        elapsedMs: step.llmDurationMs,
        model: step.model,
        promptTokens: step.promptTokens,
        completionTokens: step.completionTokens,
        cachedTokens: step.cachedTokens,
        costUsd: step.costUsd,
        responseText: step.responseText,
        exception: step.llmException,
        outcome: step.llmException ? "failed" : "completed"
      });
      if (step.code || step.stdout || step.replException) {
        events.push({
          type: "event",
          seq: ++seq,
          sessionId: graph.sessionId,
          requestId: node.requestId,
          invokeId: node.id,
          parentInvokeId: node.parentId,
          depth: node.depth,
          iteration: step.iteration,
          span: "repl_exec",
          stage: "exit",
          timestampUtc: node.startedAt,
          elapsedMs: step.replDurationMs,
          model: step.model,
          code: step.code,
          stdout: step.stdout,
          returnValue: step.replReturnValue,
          exception: step.replException,
          outcome: step.replException ? "failed" : "completed"
        });
      }
    }

    if (node.kind === "repl_user") {
      events.push({
        type: "event",
        seq: ++seq,
        sessionId: graph.sessionId,
        requestId: node.requestId,
        invokeId: node.id,
        depth: node.depth,
        span: "repl_user",
        stage: "exit",
        timestampUtc: node.startedAt,
        elapsedMs: node.durationMs,
        code: node.code,
        stdout: node.stdout,
        returnValue: node.returnValue,
        outcome: node.status
      });
    }

    events.push({
      type: "event",
      seq: ++seq,
      sessionId: graph.sessionId,
      requestId: node.requestId,
      invokeId: node.id,
      parentInvokeId: node.parentId,
      depth: node.depth,
      span: "invoke",
      stage: "exit",
      timestampUtc: node.endedAt ?? timestampUtc,
      elapsedMs: node.durationMs,
      model: node.model,
      returnValue: node.returnValue,
      exception: node.exception,
      outcome: node.status
    });
  }

  return events;
}
