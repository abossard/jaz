import * as vscode from "vscode";
import { redactRequired } from "../protocol/redact.js";
import type { JazTraceEvent } from "../protocol/types.js";

export class JazLogger implements vscode.Disposable {
  private readonly channel: vscode.LogOutputChannel;
  private secrets: string[] = [];

  constructor() {
    this.channel = vscode.window.createOutputChannel("JAZ Insights", { log: true });
  }

  public setSecrets(secrets: readonly string[]): void {
    this.secrets = secrets.filter((s) => s.length >= 4);
  }

  public show(): void {
    this.channel.show(true);
  }

  public info(message: string): void {
    this.channel.info(redactRequired(message, this.secrets));
  }

  public warn(message: string): void {
    this.channel.warn(redactRequired(message, this.secrets));
  }

  public error(message: string): void {
    this.channel.error(redactRequired(message, this.secrets));
  }

  public debug(message: string): void {
    this.channel.debug(redactRequired(message, this.secrets));
  }

  public logTraceEvent(event: JazTraceEvent): void {
    const parts: string[] = [
      `#${event.seq}`,
      `${event.span}.${event.stage}`,
      `inv=${event.invokeId.slice(0, 8)}`,
      `d=${event.depth}`
    ];

    if (event.parentInvokeId) {
      parts.push(`parent=${event.parentInvokeId.slice(0, 8)}`);
    }
    if (event.iteration !== undefined) {
      parts.push(`iter=${event.iteration}`);
    }
    if (event.elapsedMs > 0) {
      parts.push(`${event.elapsedMs.toFixed(1)}ms`);
    }
    if (event.model) {
      parts.push(`model=${event.model}`);
    }
    if (event.promptTokens !== undefined || event.completionTokens !== undefined) {
      parts.push(`tok=${event.promptTokens ?? 0}/${event.completionTokens ?? 0}`);
    }
    if (event.costUsd !== undefined && event.costUsd > 0) {
      parts.push(`$${event.costUsd.toFixed(4)}`);
    }
    if (event.outcome) {
      parts.push(`outcome=${event.outcome}`);
    }
    if (event.retryAttempt !== undefined) {
      parts.push(`retry=#${event.retryAttempt} (${event.failureKind ?? "unknown"}) delay=${event.retryDelayMs ?? 0}ms`);
    }
    if (event.exception) {
      parts.push(`err=${event.exception}`);
    }

    const line = redactRequired(parts.join(" | "), this.secrets);
    if (event.stage === "retry") {
      this.channel.warn(line);
    } else if (event.exception || event.outcome === "failed" || event.outcome === "raised" || event.outcome === "aborted") {
      this.channel.error(line);
    } else if (event.stage === "exit" || event.stage === "enter") {
      this.channel.info(line);
    } else {
      this.channel.debug(line);
    }
  }

  public dispose(): void {
    this.channel.dispose();
  }
}
