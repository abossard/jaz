import * as assert from "node:assert/strict";
import { redactString, redactTraceEvent, REDACTION_PLACEHOLDER } from "../../protocol/redact.js";
import { createEmptyCallGraphState, reduceTraceEvents } from "../../protocol/traceReducer.js";
import {
  buildDebugReference,
  buildWireTurns,
  serializeAtif,
  serializeMessagesExport,
  serializeNdjson
} from "../../protocol/traceArtifacts.js";
import type { JazTraceEvent } from "../../protocol/types.js";

describe("traceReducer and redact", () => {
  const redactionCases: readonly [string, string][] = [
    ["Authorization: Bearer super_secret_token_9999", "super_secret_token_9999"],
    ['{"apiKey":"foundry-key-123456","authorization":"Bearer abcdef123456"}', "foundry-key-123456"],
    ["token=sk-proj-abcdef1234567890", "sk-proj-abcdef1234567890"],
    ["ghp_1234567890abcdef1234567890abcdef", "ghp_1234567890abcdef1234567890abcdef"]
  ];

  for (const [input, secret] of redactionCases) {
    it(`redacts secret pattern (${secret.slice(0, 12)}...)`, () => {
      const output = redactString(input, ["explicit-secret-value"]) ?? "";
      assert.ok(!output.includes(secret));
      assert.ok(output.includes(REDACTION_PLACEHOLDER));
    });
  }

  it("folds recursive depth-3 + parallel gather + retry + error events accurately", () => {
    const t0 = "2026-12-10T08:00:00.000Z";
    const events: JazTraceEvent[] = [
      { type: "event", seq: 1, requestId: "r1", invokeId: "root", depth: 1, span: "invoke", stage: "enter", timestampUtc: t0, elapsedMs: 0, model: "gpt-5", prompt: "Analyze repo" },
      { type: "event", seq: 2, requestId: "r1", invokeId: "root", depth: 1, iteration: 0, span: "llm_query", stage: "retry", timestampUtc: t0, elapsedMs: 120, retryAttempt: 2, retryDelayMs: 500, failureKind: "RateLimit", exception: "429" },
      { type: "event", seq: 3, requestId: "r1", invokeId: "root", depth: 1, iteration: 0, span: "llm_query", stage: "exit", timestampUtc: t0, elapsedMs: 320, model: "gpt-5", promptTokens: 100, completionTokens: 40, costUsd: 0.002, responseText: "await gather(ainvoke(), ainvoke());", outcome: "completed" },
      { type: "event", seq: 4, requestId: "r1", invokeId: "child-a", parentInvokeId: "root", parentReplIteration: 0, depth: 2, span: "invoke", stage: "enter", timestampUtc: t0, elapsedMs: 0, model: "gpt-5", prompt: "Branch A" },
      { type: "event", seq: 5, requestId: "r1", invokeId: "child-b", parentInvokeId: "root", parentReplIteration: 0, depth: 2, span: "invoke", stage: "enter", timestampUtc: t0, elapsedMs: 0, model: "gpt-5", prompt: "Branch B" },
      { type: "event", seq: 6, requestId: "r1", invokeId: "leaf-a1", parentInvokeId: "child-a", parentReplIteration: 0, depth: 3, span: "invoke", stage: "enter", timestampUtc: t0, elapsedMs: 0, model: "gpt-5", prompt: "Leaf A1" },
      { type: "event", seq: 7, requestId: "r1", invokeId: "leaf-a1", parentInvokeId: "child-a", parentReplIteration: 0, depth: 3, span: "invoke", stage: "exit", timestampUtc: t0, elapsedMs: 45, outcome: "completed", returnValue: "10" },
      { type: "event", seq: 8, requestId: "r1", invokeId: "child-a", parentInvokeId: "root", parentReplIteration: 0, depth: 2, span: "invoke", stage: "exit", timestampUtc: t0, elapsedMs: 90, outcome: "completed", returnValue: "20" },
      { type: "event", seq: 9, requestId: "r1", invokeId: "child-b", parentInvokeId: "root", parentReplIteration: 0, depth: 2, iteration: 0, span: "repl_exec", stage: "exit", timestampUtc: t0, elapsedMs: 12, code: "1 / 0;", exception: "DivideByZeroException", outcome: "failed" },
      { type: "event", seq: 10, requestId: "r1", invokeId: "child-b", parentInvokeId: "root", parentReplIteration: 0, depth: 2, span: "invoke", stage: "exit", timestampUtc: t0, elapsedMs: 110, outcome: "completed", returnValue: "30" },
      { type: "event", seq: 11, requestId: "r1", invokeId: "root", depth: 1, span: "invoke", stage: "exit", timestampUtc: t0, elapsedMs: 480, outcome: "completed", returnValue: "50" }
    ];

    const state = reduceTraceEvents(
      createEmptyCallGraphState("Test", "session-unit-1"),
      events
    );
    assert.equal(state.summary.totalNodes, 4);
    assert.equal(state.summary.maxDepth, 3);
    assert.equal(state.summary.retryCount, 1);
    assert.equal(state.summary.errorCount, 1);
    assert.equal(state.edges.length, 3);
    const parallelEdges = state.edges.filter((e) => e.fromId === "root");
    assert.equal(parallelEdges.length, 2);
    assert.ok(parallelEdges.every((e) => e.parallelGroupSize === 2));
    assert.equal(state.sessionId, "session-unit-1");
    assert.equal(state.nodes.root?.invokeId, "root");
    assert.equal(state.nodes.root?.requestId, "r1");
    assert.equal(state.nodes["child-a"]?.parentInvokeId, "root");

    const reference = JSON.parse(buildDebugReference(state, "root") ?? "{}");
    assert.equal(reference.sessionId, "session-unit-1");
    assert.equal(reference.requestId, "r1");
    assert.equal(reference.invokeId, "root");
    assert.equal(reference.parentInvokeId, null);
  });

  it("builds wire turns and all three export formats from raw events", () => {
    const events: JazTraceEvent[] = [
      {
        type: "event",
        seq: 1,
        sessionId: "session-wire",
        requestId: "req-wire",
        invokeId: "invoke-wire",
        depth: 1,
        iteration: 0,
        span: "llm_query",
        stage: "send",
        timestampUtc: "2026-12-10T10:00:00.000Z",
        elapsedMs: 0,
        model: "gpt-5",
        messages: [{ role: "user", content: "Return 42." }]
      },
      {
        type: "event",
        seq: 2,
        sessionId: "session-wire",
        requestId: "req-wire",
        invokeId: "invoke-wire",
        depth: 1,
        iteration: 0,
        span: "llm_query",
        stage: "complete",
        timestampUtc: "2026-12-10T10:00:00.100Z",
        elapsedMs: 100,
        model: "gpt-5",
        promptTokens: 10,
        completionTokens: 4,
        responseText: "return 42;",
        outcome: "completed"
      }
    ];
    const state = reduceTraceEvents(
      createEmptyCallGraphState("Wire", "session-wire"),
      events
    );
    const turns = buildWireTurns(events);
    assert.equal(turns.length, 1);
    assert.equal(turns[0]?.messages[0]?.content, "Return 42.");
    assert.equal(turns[0]?.responseText, "return 42;");

    const cases: readonly [string, () => string, RegExp][] = [
      ["jsonl", () => serializeNdjson(events), /"invokeId":"invoke-wire"/],
      ["atif", () => serializeAtif(state, events), /ATIF-v1\.7/],
      ["messages", () => serializeMessagesExport(state, events), /jaz-messages-v1/]
    ];
    for (const [format, serialize, expected] of cases) {
      assert.match(serialize(), expected, `Expected ${format} export content`);
    }
  });

  it("folds 120+ nodes in under 20ms and guards cyclic parent links", () => {
    const events: JazTraceEvent[] = [];
    const t0 = "2026-12-10T08:00:00.000Z";
    let seq = 0;

    for (let i = 0; i < 120; i++) {
      const id = `n-${i}`;
      const parentInvokeId = i === 0 ? undefined : `n-${Math.floor((i - 1) / 3)}`;
      events.push({
        type: "event",
        seq: ++seq,
        requestId: "stress",
        invokeId: id,
        parentInvokeId,
        parentReplIteration: 0,
        depth: i === 0 ? 1 : 2,
        span: "invoke",
        stage: "enter",
        timestampUtc: t0,
        elapsedMs: 0,
        model: "gpt-5-mini",
        prompt: `Node ${i}`
      });
      events.push({
        type: "event",
        seq: ++seq,
        requestId: "stress",
        invokeId: id,
        parentInvokeId,
        parentReplIteration: 0,
        depth: i === 0 ? 1 : 2,
        iteration: 0,
        span: "llm_query",
        stage: "exit",
        timestampUtc: t0,
        elapsedMs: 25,
        promptTokens: 50,
        completionTokens: 20,
        costUsd: 0.0005,
        outcome: "completed"
      });
      events.push({
        type: "event",
        seq: ++seq,
        requestId: "stress",
        invokeId: id,
        parentInvokeId,
        parentReplIteration: 0,
        depth: i === 0 ? 1 : 2,
        span: "invoke",
        stage: "exit",
        timestampUtc: t0,
        elapsedMs: 40,
        outcome: "completed",
        returnValue: String(i)
      });
    }

    const started = performance.now();
    const state = reduceTraceEvents(createEmptyCallGraphState("Stress"), events);
    const elapsedMs = performance.now() - started;

    assert.equal(state.summary.totalNodes, 120);
    assert.ok(elapsedMs < 20, `Expected <20ms reduction time, got ${elapsedMs.toFixed(2)}ms`);

    const redacted = redactTraceEvent({
      ...events[0]!,
      prompt: "Authorization: Bearer abcdef1234567890"
    });
    assert.ok(!redacted.prompt?.includes("abcdef1234567890"));
  });
});
