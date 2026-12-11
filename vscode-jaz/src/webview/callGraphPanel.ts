import * as crypto from "node:crypto";
import * as vscode from "vscode";
import type {
  CallGraphState,
  ExtensionToWebviewMessage,
  WebviewToExtensionMessage
} from "../protocol/types.js";

export interface CallGraphPanelHandlers {
  readonly getState: () => CallGraphState;
  readonly getSelectedNodeId: () => string | undefined;
  readonly onOpenTrace: () => Promise<void>;
  readonly onExportTrace: () => Promise<void>;
  readonly onLiveSession: () => void;
  readonly onClearTrace: () => void;
  readonly onNewRepl: () => Promise<void>;
  readonly onOpenTutorial: () => Promise<void>;
  readonly onDropTraceContent: (fileName: string, content: string) => Promise<void>;
  readonly onSelectNode: (nodeId: string | undefined, revealInspector: boolean) => void;
}

export class CallGraphPanel implements vscode.Disposable {
  private panel: vscode.WebviewPanel | undefined;
  private flushTimer: NodeJS.Timeout | undefined;
  private disposed = false;

  constructor(
    private readonly extensionUri: vscode.Uri,
    private readonly handlers: CallGraphPanelHandlers
  ) {}

  public isOpen(): boolean {
    return Boolean(this.panel);
  }

  public show(focusNodeId?: string, preserveFocus = false): void {
    if (this.panel) {
      this.panel.reveal(this.panel.viewColumn ?? vscode.ViewColumn.Beside, preserveFocus);
      this.postImmediateState();
      if (focusNodeId) {
        this.postMessage({ type: "focusNode", nodeId: focusNodeId });
      }
      return;
    }

    const panel = vscode.window.createWebviewPanel(
      "jaz.callGraph",
      "JAZ Call Graph",
      { viewColumn: vscode.ViewColumn.Beside, preserveFocus },
      {
        enableScripts: true,
        retainContextWhenHidden: true,
        localResourceRoots: [vscode.Uri.joinPath(this.extensionUri, "dist", "webview")]
      }
    );

    this.panel = panel;
    panel.iconPath = vscode.Uri.joinPath(this.extensionUri, "media", "jaz-icon.svg");
    panel.webview.html = this.buildHtml(panel.webview);

    panel.webview.onDidReceiveMessage((raw: unknown) => {
      const msg = raw as WebviewToExtensionMessage;
      if (!msg || typeof msg !== "object") {
        return;
      }
      switch (msg.type) {
        case "ready":
          this.postImmediateState();
          if (focusNodeId) {
            this.postMessage({ type: "focusNode", nodeId: focusNodeId });
          }
          break;
        case "openTrace":
          void this.handlers.onOpenTrace();
          break;
        case "exportTrace":
          void this.handlers.onExportTrace();
          break;
        case "liveSession":
          this.handlers.onLiveSession();
          break;
        case "clearTrace":
          this.handlers.onClearTrace();
          break;
        case "newRepl":
          void this.handlers.onNewRepl();
          break;
        case "openTutorial":
          void this.handlers.onOpenTutorial();
          break;
        case "dropTraceContent":
          if (typeof msg.fileName === "string" && typeof msg.content === "string") {
            void this.handlers.onDropTraceContent(msg.fileName, msg.content);
          }
          break;
        case "selectNode":
          this.handlers.onSelectNode(msg.nodeId, Boolean(msg.revealInspector));
          break;
      }
    });

    panel.onDidDispose(() => {
      if (this.panel === panel) {
        this.panel = undefined;
      }
      if (this.flushTimer) {
        clearTimeout(this.flushTimer);
        this.flushTimer = undefined;
      }
    });
  }

  public syncSelection(nodeId: string | undefined): void {
    if (!this.panel || this.disposed) {
      return;
    }
    this.postMessage({ type: "selectNode", nodeId });
  }

  public notifyStateChanged(immediate = false): void {
    if (!this.panel || this.disposed) {
      return;
    }
    if (immediate) {
      if (this.flushTimer) {
        clearTimeout(this.flushTimer);
        this.flushTimer = undefined;
      }
      this.postImmediateState();
      return;
    }
    if (!this.flushTimer) {
      this.flushTimer = setTimeout(() => {
        this.flushTimer = undefined;
        this.postImmediateState();
      }, 40);
    }
  }

  public dispose(): void {
    this.disposed = true;
    if (this.flushTimer) {
      clearTimeout(this.flushTimer);
      this.flushTimer = undefined;
    }
    this.panel?.dispose();
    this.panel = undefined;
  }

  private postImmediateState(): void {
    if (!this.panel) {
      return;
    }
    this.postMessage({
      type: "state",
      state: this.handlers.getState(),
      selectedNodeId: this.handlers.getSelectedNodeId()
    });
  }

  private postMessage(message: ExtensionToWebviewMessage): void {
    void this.panel?.webview.postMessage(message);
  }

  private buildHtml(webview: vscode.Webview): string {
    const nonce = crypto.randomBytes(16).toString("hex");
    const scriptUri = webview.asWebviewUri(
      vscode.Uri.joinPath(this.extensionUri, "dist", "webview", "webview.js")
    );
    const styleUri = webview.asWebviewUri(
      vscode.Uri.joinPath(this.extensionUri, "dist", "webview", "webview.css")
    );
    const csp = [
      "default-src 'none'",
      `style-src ${webview.cspSource}`,
      `script-src 'nonce-${nonce}'`,
      "img-src data:",
      "connect-src 'none'",
      "font-src 'none'"
    ].join("; ");

    return `<!DOCTYPE html>
<html lang="en">
<head>
  <meta charset="UTF-8" />
  <meta http-equiv="Content-Security-Policy" content="${csp}" />
  <meta name="viewport" content="width=device-width, initial-scale=1.0" />
  <title>JAZ Call Graph</title>
  <link rel="stylesheet" href="${styleUri}" />
</head>
<body>
  <div id="app"></div>
  <script nonce="${nonce}" src="${scriptUri}"></script>
</body>
</html>`;
  }
}
