import * as fs from "node:fs";
import * as crypto from "node:crypto";
import * as path from "node:path";
import * as vscode from "vscode";
import { registerJazChatParticipant } from "./copilot/jazChatParticipant.js";
import { JazHostClient } from "./host/jazHostClient.js";
import { JazLogger } from "./logging/jazLogger.js";
import { JazNotebookController } from "./notebook/jazNotebookController.js";
import { JazNotebookSerializer } from "./notebook/jazNotebookSerializer.js";
import {
  createEmptyCallGraphState,
  reduceTraceEvent,
  reduceTraceEvents
} from "./protocol/traceReducer.js";
import {
  buildDebugReference,
  filterTraceEvents,
  serializeAtif,
  serializeMessagesExport,
  serializeNdjson,
  type TraceScope
} from "./protocol/traceArtifacts.js";
import type {
  CallGraphState,
  JazBackendKind,
  JazTraceEvent,
  VariableSummary
} from "./protocol/types.js";
import {
  CallHierarchyTreeProvider,
  ReplVariablesTreeProvider,
  type CallHierarchyItem
} from "./views/jazTreeProvider.js";
import { CallGraphPanel } from "./webview/callGraphPanel.js";
import { StepInspectorPanel } from "./webview/stepInspectorPanel.js";
import { WireTraceViewProvider } from "./webview/wireTraceViewProvider.js";

const LAST_NOTEBOOK_URI_KEY = "jaz.lastNotebookUri";
const MAX_RAW_EVENTS = 5_000;

export interface JazExtensionApi {
  readonly host: JazHostClient;
  readonly getCallGraphState: () => CallGraphState;
  readonly getSelectedNodeId: () => string | undefined;
  readonly selectCallNode: (nodeId: string | undefined, revealInspector?: boolean) => void;
  readonly getRecordedEvents: () => readonly JazTraceEvent[];
  readonly getRawEvents: () => readonly JazTraceEvent[];
  readonly getStatusBarText: () => string;
  readonly clearTrace: () => void;
  readonly refreshVars: () => Promise<void>;
}

export function activate(context: vscode.ExtensionContext): JazExtensionApi {
  const logger = new JazLogger();
  const host = new JazHostClient(context.extensionPath, logger);

  let liveSessionId = createSessionId();
  let liveGraphState: CallGraphState = createEmptyCallGraphState("Live Session", liveSessionId);
  let liveEvents: JazTraceEvent[] = [];
  let graphState: CallGraphState = liveGraphState;
  let recordedEvents: JazTraceEvent[] = [];
  let rawEvents: JazTraceEvent[] = [];
  let viewingSavedTrace = false;
  let selectedNodeId: string | undefined;
  let hasAutoOpenedWorkspace = false;

  const callHierarchyProvider = new CallHierarchyTreeProvider(() => graphState);
  const replVariablesProvider = new ReplVariablesTreeProvider();

  const statusBarItem = vscode.window.createStatusBarItem(vscode.StatusBarAlignment.Right, 100);
  const updateStatusBar = (): void => {
    if (host.isExecuting) {
      statusBarItem.text = "$(sync~spin) JAZ: Running · Stop";
      statusBarItem.tooltip = "Cancel the active JAZ run";
      statusBarItem.command = "jaz.cancelRun";
      statusBarItem.backgroundColor = new vscode.ThemeColor("statusBarItem.warningBackground");
    } else {
      statusBarItem.text = `$(sparkle) JAZ: ${host.backend} · ${host.model}`;
      statusBarItem.tooltip = "Select JAZ backend or model";
      statusBarItem.command = "jaz.selectBackend";
      statusBarItem.backgroundColor = undefined;
    }
    statusBarItem.show();
  };
  updateStatusBar();

  const refreshVars = async (): Promise<void> => {
    try {
      const res = await host.listVars(240);
      replVariablesProvider.update(res.variables);
    } catch (err) {
      logger.debug(`Skipped var refresh: ${String(err)}`);
    }
  };

  const applyLoadedTrace = (
    label: string,
    events: readonly JazTraceEvent[],
    sessionId?: string
  ): void => {
    viewingSavedTrace = true;
    const resolvedSessionId =
      sessionId ?? events.find((event) => event.sessionId)?.sessionId ?? createSessionId(label);
    const normalizedEvents = boundRawEvents(
      events.map((event) => ({ ...event, sessionId: event.sessionId ?? resolvedSessionId }))
    );
    recordedEvents = normalizedEvents;
    rawEvents = normalizedEvents;
    graphState = reduceTraceEvents(
      createEmptyCallGraphState(label, resolvedSessionId),
      normalizedEvents,
      label
    );
    selectedNodeId = graphState.selectedNodeId;
    callHierarchyProvider.refresh();
    callGraphPanel.show();
    callGraphPanel.notifyStateChanged(true);
    stepInspectorPanel.notifyStateChanged(true);
    wireTraceProvider.notifyStateChanged(true);
  };

  const openTraceFile = async (): Promise<void> => {
    const picked = await vscode.window.showOpenDialog({
      canSelectMany: false,
      openLabel: "Load JAZ Trace",
      filters: {
        "JAZ Traces (.jsonl, ATIF .json)": ["jsonl", "json"]
      }
    });
    if (!picked || picked.length === 0) {
      return;
    }

    const filePath = picked[0]!.fsPath;
    try {
      const loaded = await host.loadTrace(filePath);
      const label = `${path.basename(filePath)} (${loaded.format})`;
      applyLoadedTrace(label, loaded.events, loaded.sessionId ?? path.basename(filePath));
    } catch (err) {
      const msg = err instanceof Error ? err.message : String(err);
      void vscode.window.showErrorMessage(`Failed to load trace: ${msg}`);
    }
  };

  const dropTraceContent = async (fileName: string, content: string): Promise<void> => {
    try {
      const loaded = await host.loadTraceContent(fileName, content);
      const label = `${path.basename(fileName)} (${loaded.format})`;
      applyLoadedTrace(label, loaded.events, loaded.sessionId ?? path.basename(fileName));
    } catch (err) {
      const msg = err instanceof Error ? err.message : String(err);
      void vscode.window.showErrorMessage(`Failed to load dropped trace '${fileName}': ${msg}`);
    }
  };

  const exportTrace = async (scope: TraceScope = "all"): Promise<void> => {
    if (rawEvents.length === 0 && graphState.summary.totalNodes === 0) {
      void vscode.window.showInformationMessage("No trace events to export.");
      return;
    }
    const target = await vscode.window.showSaveDialog({
      saveLabel: "Export JAZ Trace",
      defaultUri: vscode.Uri.file("jaz-trace.jsonl"),
      filters: {
        "Raw NDJSON Trace (.jsonl)": ["jsonl"],
        "ATIF v1.7 Trajectory (.atif.json)": ["atif.json"],
        "Full LLM Wire Messages (.messages.json)": ["messages.json"]
      }
    });
    if (!target) {
      return;
    }
    const scopedEvents = filterTraceEvents(rawEvents, scope, selectedNodeId);
    const lowerPath = target.fsPath.toLowerCase();
    const serialized = lowerPath.endsWith(".atif.json")
      ? serializeAtif(graphState, scopedEvents)
      : lowerPath.endsWith(".messages.json")
        ? serializeMessagesExport(graphState, scopedEvents, scope)
        : serializeNdjson(scopedEvents);
    await vscode.workspace.fs.writeFile(target, Buffer.from(serialized, "utf8"));
    void vscode.window.showInformationMessage(`Exported JAZ trace to ${path.basename(target.fsPath)}.`);
  };

  const switchToLiveSession = (): void => {
    viewingSavedTrace = false;
    recordedEvents = [...liveEvents];
    rawEvents = recordedEvents;
    graphState = liveGraphState;
    selectedNodeId =
      selectedNodeId && graphState.nodes[selectedNodeId]
        ? selectedNodeId
        : graphState.selectedNodeId;
    callHierarchyProvider.refresh();
    callGraphPanel.notifyStateChanged(true);
    stepInspectorPanel.notifyStateChanged(true);
    wireTraceProvider.notifyStateChanged(true);
  };

  const clearTrace = (): void => {
    viewingSavedTrace = false;
    liveSessionId = createSessionId();
    liveEvents = [];
    recordedEvents = [];
    rawEvents = [];
    liveGraphState = createEmptyCallGraphState("Live Session", liveSessionId);
    graphState = liveGraphState;
    selectedNodeId = undefined;
    callHierarchyProvider.refresh();
    callGraphPanel.notifyStateChanged(true);
    stepInspectorPanel.notifyStateChanged(true);
    wireTraceProvider.notifyStateChanged(true);
  };

  const findTutorialNotebookUri = (): vscode.Uri | undefined => {
    const candidates: string[] = [];
    for (const folder of vscode.workspace.workspaceFolders ?? []) {
      candidates.push(path.join(folder.uri.fsPath, "examples", "jaz-tutorial.jaznb"));
      candidates.push(path.join(path.dirname(folder.uri.fsPath), "examples", "jaz-tutorial.jaznb"));
    }
    candidates.push(path.join(path.dirname(context.extensionPath), "examples", "jaz-tutorial.jaznb"));
    for (const candidate of candidates) {
      if (fs.existsSync(candidate)) {
        return vscode.Uri.file(candidate);
      }
    }
    return undefined;
  };

  const openNotebookByUri = async (
    uri: vscode.Uri,
    viewColumn?: vscode.ViewColumn
  ): Promise<vscode.NotebookEditor> => {
    const doc = await vscode.workspace.openNotebookDocument(uri);
    return vscode.window.showNotebookDocument(
      doc,
      viewColumn ? { viewColumn } : undefined
    );
  };

  const openTutorial = async (viewColumn?: vscode.ViewColumn): Promise<void> => {
    const tutorialUri = findTutorialNotebookUri();
    if (tutorialUri) {
      await openNotebookByUri(tutorialUri, viewColumn);
      return;
    }
    await notebookController.openNewReplNotebook(viewColumn);
  };

  const selectCallNode = (
    nodeId: string | undefined,
    revealInspector = false,
    options: { readonly syncGraph?: boolean; readonly focusGraph?: boolean } = {}
  ): void => {
    selectedNodeId = nodeId && graphState.nodes[nodeId] ? nodeId : undefined;
    graphState = { ...graphState, selectedNodeId };
    if (!viewingSavedTrace) {
      liveGraphState = { ...liveGraphState, selectedNodeId };
    }
    stepInspectorPanel.notifyStateChanged(true);
    wireTraceProvider.notifyStateChanged(true);
    if (revealInspector) {
      void stepInspectorPanel.show(true);
    }
    if (options.focusGraph && selectedNodeId) {
      callGraphPanel.show(selectedNodeId);
    } else if (options.syncGraph) {
      callGraphPanel.syncSelection(selectedNodeId);
    }
    if (selectedNodeId) {
      const item = callHierarchyProvider.findNodeItem(selectedNodeId);
      if (item) {
        void callHierarchyView.reveal(item, {
          select: true,
          focus: false,
          expand: true
        });
      }
    }
  };

  const stepInspectorPanel = new StepInspectorPanel(context.extensionUri, {
    getState: () => graphState,
    getSelectedNodeId: () => selectedNodeId,
    preparePlacement: async () => {
      if (callGraphPanel.isOpen()) {
        callGraphPanel.show(undefined, false);
        try {
          await vscode.commands.executeCommand("workbench.action.splitEditorDown");
          return vscode.ViewColumn.Active;
        } catch {
          return vscode.ViewColumn.Beside;
        }
      }
      return vscode.ViewColumn.Beside;
    },
    onSelectNode: (nodeId) => selectCallNode(nodeId, false, { syncGraph: true }),
    onFocusNodeInGraph: (nodeId) => selectCallNode(nodeId, false, { focusGraph: true })
  });

  const callGraphPanel = new CallGraphPanel(context.extensionUri, {
    getState: () => graphState,
    getSelectedNodeId: () => selectedNodeId,
    onOpenTrace: openTraceFile,
    onExportTrace: exportTrace,
    onLiveSession: switchToLiveSession,
    onClearTrace: clearTrace,
    onNewRepl: async () => {
      await notebookController.openNewReplNotebook(vscode.ViewColumn.One);
    },
    onOpenTutorial: () => openTutorial(vscode.ViewColumn.One),
    onDropTraceContent: dropTraceContent,
    onSelectNode: (nodeId, revealInspector) => {
      selectCallNode(nodeId, revealInspector);
    }
  });

  const wireTraceProvider = new WireTraceViewProvider(context.extensionUri, {
    getState: () => graphState,
    getRawEvents: () => rawEvents,
    getSelectedNodeId: () => selectedNodeId,
    onSelectNode: (nodeId) => selectCallNode(nodeId, false, { syncGraph: true }),
    onOpenCallGraph: () => callGraphPanel.show(selectedNodeId),
    onExportTrace: exportTrace
  });

  const notebookController = new JazNotebookController(host, () => {
    void refreshVars();
  });

  const recordNotebookUri = (doc: vscode.NotebookDocument | undefined): void => {
    if (
      doc &&
      doc.notebookType === JazNotebookController.NOTEBOOK_TYPE &&
      doc.uri.scheme === "file"
    ) {
      void context.workspaceState.update(LAST_NOTEBOOK_URI_KEY, doc.uri.toString());
    }
  };

  const autoOpenWorkspaceIfNeeded = async (): Promise<void> => {
    if (hasAutoOpenedWorkspace) {
      return;
    }
    const enabled = vscode.workspace.getConfiguration("jaz").get<boolean>("autoOpenWorkspace", true);
    if (!enabled) {
      return;
    }
    hasAutoOpenedWorkspace = true;

    const alreadyHasJazNotebook =
      vscode.window.visibleNotebookEditors.some(
        (ed) => ed.notebook.notebookType === JazNotebookController.NOTEBOOK_TYPE
      ) ||
      vscode.workspace.notebookDocuments.some(
        (doc) => doc.notebookType === JazNotebookController.NOTEBOOK_TYPE
      );

    if (alreadyHasJazNotebook) {
      callGraphPanel.show(undefined, true);
      await stepInspectorPanel.show(true);
      return;
    }

    const lastUriRaw = context.workspaceState.get<string>(LAST_NOTEBOOK_URI_KEY);
    let openedNotebook = false;
    if (lastUriRaw) {
      try {
        const lastUri = vscode.Uri.parse(lastUriRaw);
        await vscode.workspace.fs.stat(lastUri);
        await openNotebookByUri(lastUri, vscode.ViewColumn.One);
        openedNotebook = true;
      } catch {
        // Fall through to workspace tutorial or untitled REPL.
      }
    }

    if (!openedNotebook) {
      const tutorialUri = findTutorialNotebookUri();
      if (tutorialUri) {
        await openNotebookByUri(tutorialUri, vscode.ViewColumn.One);
      } else {
        await notebookController.openNewReplNotebook(vscode.ViewColumn.One);
      }
    }

    callGraphPanel.show(undefined, true);
    await stepInspectorPanel.show(true);
  };

  const callHierarchyView = vscode.window.createTreeView("jaz.callHierarchy", {
    treeDataProvider: callHierarchyProvider,
    showCollapseAll: true
  });

  const hierarchyVisibilitySub = callHierarchyView.onDidChangeVisibility((e) => {
    if (e.visible) {
      void autoOpenWorkspaceIfNeeded();
    }
  });

  const statusSub = host.onStatusChanged((status) => {
    notebookController.updateDescription(status.backend, status.model);
    updateStatusBar();
  });

  const executionSub = host.onExecutionChanged(() => {
    updateStatusBar();
  });

  const traceSub = host.onTraceEvent((evt) => {
    const event = { ...evt, sessionId: evt.sessionId ?? liveSessionId };
    liveEvents = boundRawEvents([...liveEvents, event]);
    liveGraphState = reduceTraceEvent(liveGraphState, event);
    if (!viewingSavedTrace) {
      recordedEvents = liveEvents;
      rawEvents = liveEvents;
      graphState = liveGraphState;
      if (!selectedNodeId && graphState.selectedNodeId) {
        selectedNodeId = graphState.selectedNodeId;
      }
      callHierarchyProvider.refresh();
      callGraphPanel.notifyStateChanged(false);
      stepInspectorPanel.notifyStateChanged(false);
      wireTraceProvider.notifyStateChanged(false);
    }
  });

  const selectBackendCommand = vscode.commands.registerCommand("jaz.selectBackend", async () => {
    const backendPick = await vscode.window.showQuickPick<
      vscode.QuickPickItem & { readonly backend: JazBackendKind }
    >(
      [
        {
          label: "VS Code Language Model (Copilot)",
          description: "vscode-lm",
          detail: "Bridge JAZ agent turns through VS Code's native vscode.lm API",
          backend: "vscode-lm"
        },
        {
          label: "GitHub Copilot SDK",
          description: "copilot",
          detail: "Use the .NET JAZ Copilot backend directly",
          backend: "copilot"
        },
        {
          label: "Azure AI Foundry",
          description: "foundry",
          detail: "Use a configured Azure AI Foundry / OpenAI endpoint",
          backend: "foundry"
        },
        {
          label: "Mock (Offline deterministic)",
          description: "mock",
          detail: "Local offline mock responder for testing and fast iteration",
          backend: "mock"
        }
      ],
      { placeHolder: `Select JAZ backend (current: ${host.backend} · ${host.model})` }
    );
    if (!backendPick) {
      return;
    }

    let chosenModel: string | undefined;
    let endpoint: string | undefined;
    let apiKey: string | undefined;

    if (backendPick.backend === "vscode-lm") {
      const models = await vscode.lm.selectChatModels();
      if (models.length > 0) {
        const picked = await vscode.window.showQuickPick(
          [
            { label: "auto", description: "Default Copilot model" },
            ...models.map((m) => ({
              label: m.id,
              description: `${m.vendor} · ${m.family}`,
              detail: m.name
            }))
          ],
          { placeHolder: "Select VS Code Language Model" }
        );
        chosenModel = picked?.label;
      }
    } else if (backendPick.backend === "foundry") {
      const cfg = vscode.workspace.getConfiguration("jaz");
      endpoint = await vscode.window.showInputBox({
        prompt: "Azure AI Foundry HTTPS endpoint",
        value: cfg.get<string>("foundryEndpoint") ?? ""
      });
      if (!endpoint) {
        return;
      }
      apiKey = await vscode.window.showInputBox({
        prompt: "Foundry API key (optional if using env var)",
        password: true
      });
      chosenModel = await vscode.window.showInputBox({
        prompt: "Model or deployment name",
        value: cfg.get<string>("model") ?? "gpt-5-mini"
      });
    } else if (backendPick.backend === "copilot") {
      chosenModel = await vscode.window.showInputBox({
        prompt: "Copilot model ID (or 'auto')",
        value: "auto"
      });
    }

    try {
      const configured = await host.configure({
        backend: backendPick.backend,
        model: chosenModel,
        endpoint,
        apiKey
      });
      void vscode.window.showInformationMessage(
        `JAZ configured: ${configured.backend} · ${configured.model}`
      );
    } catch (err) {
      const msg = err instanceof Error ? err.message : String(err);
      void vscode.window.showErrorMessage(`Failed to configure JAZ: ${msg}`);
    }
  });

  context.subscriptions.push(
    logger,
    host,
    statusBarItem,
    statusSub,
    executionSub,
    traceSub,
    hierarchyVisibilitySub,
    callHierarchyView,
    callHierarchyProvider,
    replVariablesProvider,
    callGraphPanel,
    stepInspectorPanel,
    wireTraceProvider,
    notebookController,
    vscode.window.onDidChangeActiveNotebookEditor((editor) => recordNotebookUri(editor?.notebook)),
    vscode.workspace.onDidOpenNotebookDocument((doc) => recordNotebookUri(doc)),
    vscode.workspace.registerNotebookSerializer(
      JazNotebookController.NOTEBOOK_TYPE,
      new JazNotebookSerializer(),
      { transientOutputs: true }
    ),
    vscode.window.registerTreeDataProvider("jaz.replVariables", replVariablesProvider),
    vscode.window.registerWebviewViewProvider(
      WireTraceViewProvider.VIEW_ID,
      wireTraceProvider,
      { webviewOptions: { retainContextWhenHidden: true } }
    ),
    registerJazChatParticipant(
      context.extensionUri,
      host,
      () => graphState,
      () => void refreshVars(),
      () => callGraphPanel.show()
    ),
    vscode.commands.registerCommand("jaz.newRepl", () => notebookController.openNewReplNotebook()),
    vscode.commands.registerCommand("jaz.openTutorial", () => openTutorial()),
    vscode.commands.registerCommand("jaz.openCallGraph", () => callGraphPanel.show()),
    vscode.commands.registerCommand("jaz.openStepInspector", () => stepInspectorPanel.show()),
    vscode.commands.registerCommand("jaz.exportTrace", () => exportTrace("all")),
    vscode.commands.registerCommand("jaz.openTraceFile", openTraceFile),
    vscode.commands.registerCommand("jaz.clearTrace", clearTrace),
    vscode.commands.registerCommand("jaz.clearConversation", async () => {
      const res = await host.clearConversation();
      await refreshVars();
      void vscode.window.showInformationMessage(
        `Cleared JAZ conversation (${res.preservedVarCount} REPL variables preserved).`
      );
    }),
    vscode.commands.registerCommand("jaz.cancelRun", async () => {
      const cancelled = await host.cancelActiveRun();
      if (cancelled) {
        void vscode.window.showInformationMessage("Cancelled active JAZ run.");
      }
    }),
    vscode.commands.registerCommand("jaz.refreshVars", refreshVars),
    vscode.commands.registerCommand("jaz.resetVars", async () => {
      const confirmed = await vscode.window.showWarningMessage(
        "Reset all live REPL variables and execution history?",
        { modal: true },
        "Reset Variables"
      );
      if (confirmed !== "Reset Variables") {
        return;
      }
      const res = await host.resetVars();
      await refreshVars();
      void vscode.window.showInformationMessage(
        `Reset ${res.clearedVarCount} REPL variable${res.clearedVarCount === 1 ? "" : "s"}.`
      );
    }),
    vscode.commands.registerCommand("jaz.inspectVar", async (arg?: string | VariableSummary) => {
      const target =
        extractVarName(arg) ??
        (await vscode.window.showInputBox({ prompt: "Variable name or C# expression to inspect" }));
      if (!target) {
        return;
      }
      const res = await host.inspectVar(target);
      const doc = await vscode.workspace.openTextDocument({
        language: "text",
        content: `${res.name} (${res.typeName})\n${"=".repeat(40)}\n${res.value}\n`
      });
      await vscode.window.showTextDocument(doc, { preview: true, viewColumn: vscode.ViewColumn.Beside });
    }),
    vscode.commands.registerCommand("jaz.copyVarValue", async (arg?: string | VariableSummary) => {
      const target = extractVarName(arg);
      if (!target) {
        return;
      }
      const res = await host.inspectVar(target);
      await vscode.env.clipboard.writeText(res.value);
      void vscode.window.showInformationMessage(`Copied value of '${res.name}'.`);
    }),
    vscode.commands.registerCommand("jaz.focusCallNode", (arg?: string | CallHierarchyItem) => {
      const nodeId = extractCallNodeId(arg);
      if (nodeId) {
        selectCallNode(nodeId, false, { focusGraph: true });
      } else {
        callGraphPanel.show();
      }
    }),
    vscode.commands.registerCommand("jaz.inspectCallNode", (arg?: string | CallHierarchyItem) => {
      const nodeId = extractCallNodeId(arg);
      if (nodeId) {
        selectCallNode(nodeId, true, { syncGraph: true });
      } else {
        void stepInspectorPanel.show(false);
      }
    }),
    vscode.commands.registerCommand("jaz.copyInvokeId", async (arg?: string | CallHierarchyItem) => {
      const nodeId = extractCallNodeId(arg) ?? selectedNodeId;
      const node = nodeId ? graphState.nodes[nodeId] : undefined;
      if (!node) {
        void vscode.window.showInformationMessage("Select a JAZ call before copying its invoke ID.");
        return;
      }
      await vscode.env.clipboard.writeText(node.invokeId ?? node.id);
      void vscode.window.showInformationMessage("Copied invoke ID.");
    }),
    vscode.commands.registerCommand("jaz.copyDebugRef", async (arg?: string | CallHierarchyItem) => {
      const reference = buildDebugReference(
        graphState,
        extractCallNodeId(arg) ?? selectedNodeId
      );
      if (!reference) {
        void vscode.window.showInformationMessage("Select a JAZ call before copying its debug reference.");
        return;
      }
      await vscode.env.clipboard.writeText(reference);
      void vscode.window.showInformationMessage("Copied debug reference.");
    }),
    vscode.commands.registerCommand("jaz.restartHost", async () => {
      const init = await host.restart();
      await refreshVars();
      void vscode.window.showInformationMessage(
        `JAZ host restarted (${init.backend} · ${init.model}).`
      );
    }),
    selectBackendCommand
  );

  return {
    host,
    getCallGraphState: () => graphState,
    getSelectedNodeId: () => selectedNodeId,
    selectCallNode: (nodeId, revealInspector) => selectCallNode(nodeId, revealInspector, { syncGraph: true }),
    getRecordedEvents: () => recordedEvents,
    getRawEvents: () => rawEvents,
    getStatusBarText: () => statusBarItem.text,
    clearTrace,
    refreshVars
  };
}

function extractVarName(arg: string | VariableSummary | undefined): string | undefined {
  if (typeof arg === "string") {
    return arg;
  }
  if (arg && typeof arg === "object" && "name" in arg && typeof arg.name === "string") {
    return arg.name;
  }
  return undefined;
}

function extractCallNodeId(arg: string | CallHierarchyItem | undefined): string | undefined {
  if (typeof arg === "string") {
    return arg;
  }
  if (arg && typeof arg === "object" && "kind" in arg) {
    return arg.kind === "node" ? arg.node.id : arg.nodeId;
  }
  return undefined;
}

function createSessionId(label?: string): string {
  const suffix = crypto.randomUUID();
  return label ? `${label}:${suffix.slice(0, 8)}` : `jaz:${suffix}`;
}

function boundRawEvents(events: readonly JazTraceEvent[]): JazTraceEvent[] {
  return events.length <= MAX_RAW_EVENTS
    ? [...events]
    : [...events.slice(events.length - MAX_RAW_EVENTS)];
}

export function deactivate(): void {
  // All resources are cleaned up via context.subscriptions.
}
