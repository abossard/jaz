import * as crypto from "node:crypto";
import * as vscode from "vscode";
import type {
  CallGraphState,
  InspectorExtensionToWebviewMessage,
  InspectorWebviewToExtensionMessage
} from "../protocol/types.js";

export interface StepInspectorHandlers {
  readonly getState: () => CallGraphState;
  readonly getSelectedNodeId: () => string | undefined;
  readonly preparePlacement: () => Promise<vscode.ViewColumn>;
  readonly onSelectNode: (nodeId: string) => void;
  readonly onFocusNodeInGraph: (nodeId: string) => void;
}

export class StepInspectorPanel implements vscode.Disposable {
  private panel: vscode.WebviewPanel | undefined;
  private flushTimer: NodeJS.Timeout | undefined;
  private disposed = false;

  constructor(
    private readonly extensionUri: vscode.Uri,
    private readonly handlers: StepInspectorHandlers
  ) {}

  public async show(preserveFocus = false): Promise<void> {
    if (this.panel) {
      this.panel.reveal(this.panel.viewColumn ?? vscode.ViewColumn.Beside, preserveFocus);
      this.postImmediateState();
      return;
    }

    const viewColumn = await this.handlers.preparePlacement();
    const panel = vscode.window.createWebviewPanel(
      "jaz.stepInspector",
      "JAZ Step Inspector",
      { viewColumn, preserveFocus },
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
      const msg = raw as InspectorWebviewToExtensionMessage;
      if (!msg || typeof msg !== "object") {
        return;
      }
      switch (msg.type) {
        case "ready":
          this.postImmediateState();
          break;
        case "selectNode":
          if (msg.nodeId) {
            this.handlers.onSelectNode(msg.nodeId);
          }
          break;
        case "focusNode":
          if (msg.nodeId) {
            this.handlers.onFocusNodeInGraph(msg.nodeId);
          }
          break;
        case "copyText":
          if (typeof msg.text === "string") {
            void vscode.env.clipboard.writeText(msg.text);
          }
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

  public syncSelection(): void {
    this.postImmediateState();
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
    const message: InspectorExtensionToWebviewMessage = {
      type: "state",
      state: this.handlers.getState(),
      selectedNodeId: this.handlers.getSelectedNodeId()
    };
    void this.panel.webview.postMessage(message);
  }

  private buildHtml(webview: vscode.Webview): string {
    const nonce = crypto.randomBytes(16).toString("hex");
    const scriptUri = webview.asWebviewUri(
      vscode.Uri.joinPath(this.extensionUri, "dist", "webview", "inspector.js")
    );
    const styleUri = webview.asWebviewUri(
      vscode.Uri.joinPath(this.extensionUri, "dist", "webview", "inspector.css")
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
  <title>JAZ Step Inspector</title>
  <link rel="stylesheet" href="${styleUri}" />
</head>
<body>
  <div id="inspector-app"></div>
  <script nonce="${nonce}" src="${scriptUri}"></script>
</body>
</html>`;
  }
}
