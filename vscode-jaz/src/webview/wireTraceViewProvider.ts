import * as crypto from "node:crypto";
import * as vscode from "vscode";
import type {
  CallGraphState,
  JazTraceEvent,
  WireTraceExtensionToWebviewMessage,
  WireTraceWebviewToExtensionMessage
} from "../protocol/types.js";
import type { TraceScope } from "../protocol/traceArtifacts.js";

export interface WireTraceHandlers {
  readonly getState: () => CallGraphState;
  readonly getRawEvents: () => readonly JazTraceEvent[];
  readonly getSelectedNodeId: () => string | undefined;
  readonly onSelectNode: (nodeId: string | undefined) => void;
  readonly onOpenCallGraph: () => void;
  readonly onExportTrace: (scope: TraceScope) => Promise<void>;
}

export class WireTraceViewProvider
  implements vscode.WebviewViewProvider, vscode.Disposable
{
  public static readonly VIEW_ID = "jaz.wireTrace";

  private view: vscode.WebviewView | undefined;
  private flushTimer: NodeJS.Timeout | undefined;
  private disposed = false;

  constructor(
    private readonly extensionUri: vscode.Uri,
    private readonly handlers: WireTraceHandlers
  ) {}

  public resolveWebviewView(webviewView: vscode.WebviewView): void {
    this.view = webviewView;
    webviewView.webview.options = {
      enableScripts: true,
      localResourceRoots: [vscode.Uri.joinPath(this.extensionUri, "dist", "webview")]
    };
    webviewView.webview.html = this.buildHtml(webviewView.webview);

    webviewView.webview.onDidReceiveMessage((raw: unknown) => {
      const msg = raw as WireTraceWebviewToExtensionMessage;
      if (!msg || typeof msg !== "object") {
        return;
      }
      switch (msg.type) {
        case "ready":
          this.postImmediateState();
          break;
        case "selectNode":
          this.handlers.onSelectNode(msg.nodeId);
          break;
        case "copyText":
          if (typeof msg.text === "string") {
            void vscode.env.clipboard.writeText(msg.text);
          }
          break;
        case "exportTrace":
          void this.handlers.onExportTrace(msg.scope);
          break;
        case "openCallGraph":
          this.handlers.onOpenCallGraph();
          break;
      }
    });

    webviewView.onDidDispose(() => {
      if (this.view === webviewView) {
        this.view = undefined;
      }
    });
  }

  public notifyStateChanged(immediate = false): void {
    if (!this.view || this.disposed) {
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
    this.view = undefined;
  }

  private postImmediateState(): void {
    if (!this.view) {
      return;
    }
    const message: WireTraceExtensionToWebviewMessage = {
      type: "state",
      state: this.handlers.getState(),
      rawEvents: this.handlers.getRawEvents(),
      selectedNodeId: this.handlers.getSelectedNodeId()
    };
    void this.view.webview.postMessage(message);
  }

  private buildHtml(webview: vscode.Webview): string {
    const nonce = crypto.randomBytes(16).toString("hex");
    const scriptUri = webview.asWebviewUri(
      vscode.Uri.joinPath(this.extensionUri, "dist", "webview", "wireTrace.js")
    );
    const styleUri = webview.asWebviewUri(
      vscode.Uri.joinPath(this.extensionUri, "dist", "webview", "wireTrace.css")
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
  <title>JAZ Wire and Raw Trace</title>
  <link rel="stylesheet" href="${styleUri}" />
</head>
<body>
  <div id="wire-app"></div>
  <script nonce="${nonce}" src="${scriptUri}"></script>
</body>
</html>`;
  }
}
