import {
  spawn,
  spawnSync,
  type ChildProcessWithoutNullStreams
} from "node:child_process";
import * as fs from "node:fs";
import * as path from "node:path";
import * as vscode from "vscode";
import type { JazLogger } from "../logging/jazLogger.js";
import { unwrapCodeFence } from "./unwrapCodeFence.js";
import { selectLanguageModel as selectAvailableLanguageModel } from "./languageModelSelection.js";
import { redactRequired, redactTraceEvent } from "../protocol/redact.js";
import type {
  CancelResult,
  ClearConversationResult,
  ConfigureParams,
  ConfigureResult,
  ExecuteCSharpParams,
  ExecuteCSharpResult,
  InitializeResult,
  InspectVarResult,
  InvokeAgentParams,
  InvokeAgentResult,
  JazBackendKind,
  JazTraceEvent,
  ListModelsResult,
  ListVarsResult,
  LmCompleteParams,
  LmCompleteResult,
  LoadTraceResult,
  ResetVarsResult,
  StdioError,
  StdioHostRequestMessage,
  StdioHostResponseMessage,
  StdioStdoutMessage
} from "../protocol/types.js";

interface PendingRequest {
  readonly resolve: (value: unknown) => void;
  readonly reject: (reason: Error) => void;
}

export interface HostLaunchSpec {
  readonly command: string;
  readonly args: readonly string[];
  readonly cwd: string;
}

interface JazHostClientOptions {
  readonly environment?: NodeJS.ProcessEnv;
  readonly installedHostCandidates?: readonly string[];
  readonly workspaceRoots?: readonly string[];
}

export class JazHostClient implements vscode.Disposable {
  private readonly traceEmitter = new vscode.EventEmitter<JazTraceEvent>();
  private readonly statusEmitter = new vscode.EventEmitter<{ backend: string; model: string; running: boolean }>();
  private readonly executionEmitter = new vscode.EventEmitter<{ executing: boolean; activeCount: number }>();
  private readonly pending = new Map<string, PendingRequest>();
  private readonly activeExecutionIds = new Set<string>();
  private readonly activeLmCts = new Map<string, vscode.CancellationTokenSource>();
  private readonly scopedChatModelsByRequestId = new Map<string, vscode.LanguageModelChat>();
  private readonly secrets = new Set<string>();
  private readonly environment: NodeJS.ProcessEnv;
  private readonly installedHostCandidates: readonly string[] | undefined;
  private readonly workspaceRoots: readonly string[] | undefined;

  private child: ChildProcessWithoutNullStreams | undefined;
  private stdoutBuffer = "";
  private requestCounter = 0;
  private startPromise: Promise<InitializeResult> | undefined;
  private disposed = false;
  private crashCount = 0;
  private activeBackend: JazBackendKind = "vscode-lm";
  private activeModel = "auto";

  public readonly onTraceEvent = this.traceEmitter.event;
  public readonly onStatusChanged = this.statusEmitter.event;
  public readonly onExecutionChanged = this.executionEmitter.event;

  constructor(
    private readonly extensionPath: string,
    private readonly logger: JazLogger,
    options: JazHostClientOptions = {}
  ) {
    this.environment = options.environment ?? process.env;
    this.installedHostCandidates = options.installedHostCandidates;
    this.workspaceRoots = options.workspaceRoots;
  }

  public get backend(): JazBackendKind {
    return this.activeBackend;
  }

  public get model(): string {
    return this.activeModel;
  }

  public get isExecuting(): boolean {
    return this.activeExecutionIds.size > 0;
  }

  public async ensureStarted(): Promise<InitializeResult> {
    if (this.disposed) {
      throw new Error("JazHostClient has been disposed.");
    }
    if (this.child && !this.child.killed && this.child.exitCode === null && this.startPromise) {
      return this.startPromise;
    }

    this.startPromise = this.spawnAndInitialize();
    try {
      return await this.startPromise;
    } catch (error) {
      this.startPromise = undefined;
      throw error;
    }
  }

  public async restart(): Promise<InitializeResult> {
    await this.stopChild();
    this.crashCount = 0;
    return this.ensureStarted();
  }

  public async configure(params: ConfigureParams): Promise<ConfigureResult> {
    if (params.apiKey && params.apiKey.length >= 4) {
      this.secrets.add(params.apiKey);
      this.logger.setSecrets(Array.from(this.secrets));
    }
    await this.ensureStarted();
    const res = await this.sendRequest<ConfigureResult>("configure", params);
    this.activeBackend = res.backend;
    this.activeModel = res.model;
    this.statusEmitter.fire({ backend: this.activeBackend, model: this.activeModel, running: true });
    return res;
  }

  public async executeCSharp(
    params: ExecuteCSharpParams,
    token?: vscode.CancellationToken
  ): Promise<ExecuteCSharpResult> {
    await this.ensureStarted();
    const requestId = this.nextRequestId();
    return this.trackExecution(requestId, () =>
      this.sendCancellableRequest<ExecuteCSharpResult>(
        requestId,
        "execute_csharp",
        params,
        token
      )
    );
  }

  public async invokeAgent(
    params: InvokeAgentParams,
    token?: vscode.CancellationToken,
    chatModel?: vscode.LanguageModelChat
  ): Promise<InvokeAgentResult> {
    await this.ensureStarted();
    const requestId = this.nextRequestId();
    if (chatModel) {
      this.scopedChatModelsByRequestId.set(requestId, chatModel);
    }

    try {
      return await this.trackExecution(requestId, () =>
        this.sendCancellableRequest<InvokeAgentResult>(
          requestId,
          "invoke_agent",
          params,
          token
        )
      );
    } finally {
      this.scopedChatModelsByRequestId.delete(requestId);
    }
  }

  public async cancelActiveRun(): Promise<boolean> {
    const activeIds = Array.from(this.activeExecutionIds);
    if (activeIds.length === 0) {
      return false;
    }
    const results = await Promise.all(
      activeIds.map((id) =>
        this.cancel(id).catch(() => ({ requestId: id, cancelled: false }))
      )
    );
    return results.some((r) => r.cancelled);
  }

  public async cancel(requestId: string): Promise<CancelResult> {
    const lmCts = this.activeLmCts.get(requestId);
    if (lmCts) {
      lmCts.cancel();
    }
    if (!this.child || this.child.exitCode !== null) {
      return { requestId, cancelled: false };
    }
    return this.sendRequest<CancelResult>("cancel", { requestId });
  }

  public async listVars(maxValueLength = 240): Promise<ListVarsResult> {
    await this.ensureStarted();
    return this.sendRequest<ListVarsResult>("list_vars", { maxValueLength });
  }

  public async inspectVar(nameOrExpression: string, maxLength = 8000): Promise<InspectVarResult> {
    await this.ensureStarted();
    return this.sendRequest<InspectVarResult>("inspect_var", { nameOrExpression, maxLength });
  }

  public async clearConversation(): Promise<ClearConversationResult> {
    await this.ensureStarted();
    return this.sendRequest<ClearConversationResult>("clear_conversation");
  }

  public async resetVars(): Promise<ResetVarsResult> {
    await this.ensureStarted();
    return this.sendRequest<ResetVarsResult>("reset_vars");
  }

  public async listModels(): Promise<ListModelsResult> {
    await this.ensureStarted();
    return this.sendRequest<ListModelsResult>("list_models");
  }

  public async loadTrace(filePath: string): Promise<LoadTraceResult> {
    await this.ensureStarted();
    const loaded = await this.sendRequest<LoadTraceResult>("load_trace", { path: filePath });
    const secretList = Array.from(this.secrets);
    return {
      ...loaded,
      events: loaded.events.map((evt) => redactTraceEvent(evt, secretList))
    };
  }

  public async loadTraceContent(fileName: string, content: string): Promise<LoadTraceResult> {
    await this.ensureStarted();
    const loaded = await this.sendRequest<LoadTraceResult>("load_trace", {
      fileName,
      content
    });
    const secretList = Array.from(this.secrets);
    return {
      ...loaded,
      events: loaded.events.map((evt) => redactTraceEvent(evt, secretList))
    };
  }

  public dispose(): void {
    if (this.disposed) {
      return;
    }
    this.disposed = true;
    this.scopedChatModelsByRequestId.clear();
    this.activeExecutionIds.clear();
    void this.stopChild();
    this.traceEmitter.dispose();
    this.statusEmitter.dispose();
    this.executionEmitter.dispose();
  }

  private async trackExecution<T>(requestId: string, run: () => Promise<T>): Promise<T> {
    this.activeExecutionIds.add(requestId);
    this.executionEmitter.fire({ executing: true, activeCount: this.activeExecutionIds.size });
    try {
      return await run();
    } finally {
      this.activeExecutionIds.delete(requestId);
      this.executionEmitter.fire({
        executing: this.activeExecutionIds.size > 0,
        activeCount: this.activeExecutionIds.size
      });
    }
  }

  private async spawnAndInitialize(): Promise<InitializeResult> {
    const config = vscode.workspace.getConfiguration("jaz");
    const backend = (config.get<JazBackendKind>("backend") ?? "vscode-lm");
    const model = config.get<string>("model") ?? "auto";
    const endpoint = config.get<string>("foundryEndpoint") ?? "";
    const maxIterations = config.get<number>("maxIterations") ?? 24;
    const maxCost = config.get<number | null>("maxCost");
    const copilotCliPath = config.get<string>("copilotCliPath") ?? "";

    const spec = this.resolveLaunchSpec(config.get<string>("binaryPath") ?? "", backend, model, endpoint, maxIterations, maxCost);
    this.logger.info(`Starting JAZ stdio host: ${spec.command} ${spec.args.join(" ")}`);

    const env: NodeJS.ProcessEnv = { ...this.environment };
    // Avoid EVAL.md #10: do not inherit an incompatible COPILOT_CLI_PATH from parent shells.
    if (copilotCliPath.trim().length > 0) {
      env.COPILOT_CLI_PATH = copilotCliPath.trim();
    } else {
      delete env.COPILOT_CLI_PATH;
    }

    const child = spawn(spec.command, [...spec.args], {
      cwd: spec.cwd,
      env,
      stdio: ["pipe", "pipe", "pipe"]
    });

    this.child = child;
    this.stdoutBuffer = "";

    child.stdout.setEncoding("utf8");
    child.stdout.on("data", (chunk: string) => this.handleStdoutChunk(chunk));

    child.stderr.setEncoding("utf8");
    child.stderr.on("data", (chunk: string) => {
      const cleaned = redactRequired(chunk.trim(), Array.from(this.secrets));
      if (cleaned.length > 0) {
        this.logger.warn(`[jaz stderr] ${cleaned}`);
      }
    });

    child.on("exit", (code, signal) => {
      const wasCurrent = this.child === child;
      if (wasCurrent) {
        this.child = undefined;
        this.startPromise = undefined;
      }
      this.statusEmitter.fire({ backend: this.activeBackend, model: this.activeModel, running: false });
      this.rejectAllPending(new Error(`JAZ host exited (code=${code ?? "null"}, signal=${signal ?? "none"}).`));

      if (!this.disposed && wasCurrent && code !== 0) {
        this.crashCount += 1;
        this.logger.error(`JAZ host crashed (count=${this.crashCount}, code=${code}, signal=${signal}).`);
        if (this.crashCount <= 3) {
          const delayMs = Math.min(2000, 300 * this.crashCount);
          setTimeout(() => {
            if (!this.disposed) {
              this.logger.info("Automatically restarting JAZ stdio host after unexpected exit.");
              void this.ensureStarted().catch((err: unknown) => {
                this.logger.error(`JAZ host auto-restart failed: ${String(err)}`);
              });
            }
          }, delayMs);
        }
      }
    });

    child.on("error", (err) => {
      this.logger.error(`Failed to launch JAZ host process: ${err.message}`);
      this.rejectAllPending(err);
    });

    const initResult = await this.sendRequest<InitializeResult>("initialize", {
      clientName: "jaz-vscode",
      clientVersion: "0.1.0"
    });

    this.crashCount = 0;
    this.activeBackend = initResult.backend;
    this.activeModel = initResult.model;
    this.statusEmitter.fire({ backend: this.activeBackend, model: this.activeModel, running: true });
    this.logger.info(
      `JAZ stdio host ready (protocol=${initResult.protocolVersion}, runtime=${initResult.runtimeVersion}, backend=${initResult.backend}, model=${initResult.model})`
    );
    return initResult;
  }

  public resolveLaunchSpec(
    configuredBinaryPath: string,
    backend: JazBackendKind,
    model: string,
    endpoint: string,
    maxIterations: number,
    maxCost: number | null | undefined
  ): HostLaunchSpec {
    const commonArgs: string[] = ["--serve-stdio", "--backend", backend];
    if (model.trim().length > 0 && model.trim() !== "auto") {
      commonArgs.push("--model", model.trim());
    }
    if (backend === "foundry" && endpoint.trim().length > 0) {
      commonArgs.push("--endpoint", endpoint.trim());
    }
    if (Number.isFinite(maxIterations) && maxIterations > 0) {
      commonArgs.push("--max-iterations", String(Math.floor(maxIterations)));
    }
    if (typeof maxCost === "number" && Number.isFinite(maxCost) && maxCost >= 0) {
      commonArgs.push("--max-cost", String(maxCost));
    }

    const searchRoots = this.collectSearchRoots();
    const launchCwd = searchRoots[0] ?? this.extensionPath;

    if (configuredBinaryPath.trim().length > 0) {
      const explicit = path.resolve(configuredBinaryPath.trim());
      if (!this.isExecutableFile(explicit) || !this.verifyPathHost(explicit)) {
        throw new Error(
          `Configured jaz.binaryPath '${explicit}' is not a valid JAZ stdio host. ` +
          "Its --help output must advertise --serve-stdio."
        );
      }
      return { command: explicit, args: commonArgs, cwd: launchCwd };
    }

    const rid =
      process.platform === "darwin"
        ? process.arch === "arm64"
          ? "osx-arm64"
          : "osx-x64"
        : process.platform === "win32"
          ? "win-x64"
          : process.arch === "arm64"
            ? "linux-arm64"
            : "linux-x64";
    const exeName = process.platform === "win32" ? "jaz.exe" : "jaz";

    const bundledNative = path.join(this.extensionPath, "bin", rid, exeName);
    if (this.isExecutableFile(bundledNative)) {
      return { command: bundledNative, args: commonArgs, cwd: launchCwd };
    }

    const repoRoots = searchRoots.filter((root) =>
      fs.existsSync(path.join(root, "Jaz.slnx")) &&
      fs.existsSync(path.join(root, "src", "Jaz.Cli", "Jaz.Cli.csproj"))
    );

    for (const root of repoRoots) {
      const nativeCandidate = path.join(
        root,
        "src",
        "Jaz.Cli",
        "bin",
        "Release",
        "net11.0",
        rid,
        "publish",
        exeName
      );
      if (this.isExecutableFile(nativeCandidate)) {
        return { command: nativeCandidate, args: commonArgs, cwd: root };
      }
    }

    for (const candidate of this.collectInstalledHostCandidates()) {
      if (this.isExecutableFile(candidate) && this.verifyPathHost(candidate)) {
        return { command: candidate, args: commonArgs, cwd: launchCwd };
      }
    }

    const managedHost = path.join(this.extensionPath, "bin", "host", "jaz.dll");
    if (fs.existsSync(managedHost) && fs.statSync(managedHost).isFile()) {
      return {
        command: "dotnet",
        args: [managedHost, ...commonArgs],
        cwd: this.extensionPath
      };
    }

    for (const root of repoRoots) {
      const cliProject = path.join(root, "src", "Jaz.Cli", "Jaz.Cli.csproj");
      return {
        command: "dotnet",
        args: ["run", "--project", cliProject, "-c", "Release", "--", ...commonArgs],
        cwd: root
      };
    }

    this.verifyPathHostOrThrow("jaz");
    return {
      command: "jaz",
      args: commonArgs,
      cwd: launchCwd
    };
  }

  private collectSearchRoots(): string[] {
    if (this.workspaceRoots !== undefined) {
      return Array.from(new Set(this.workspaceRoots.map((root) => path.resolve(root))));
    }

    const roots: string[] = [];
    for (const folder of vscode.workspace.workspaceFolders ?? []) {
      roots.push(folder.uri.fsPath);
      roots.push(path.dirname(folder.uri.fsPath));
    }
    roots.push(path.dirname(this.extensionPath));
    roots.push(this.extensionPath);
    return Array.from(new Set(roots));
  }

  private collectInstalledHostCandidates(): string[] {
    if (this.installedHostCandidates !== undefined) {
      return [...this.installedHostCandidates];
    }

    if (process.platform === "win32") {
      const candidates: string[] = [];
      if (this.environment.USERPROFILE) {
        candidates.push(
          path.join(this.environment.USERPROFILE, ".local", "bin", "jaz.exe")
        );
      }
      if (this.environment.LOCALAPPDATA) {
        candidates.push(
          path.join(this.environment.LOCALAPPDATA, "jaz", "jaz.exe")
        );
      }
      return candidates.filter(
        (candidate, index) =>
          candidates.indexOf(candidate) === index &&
          fs.existsSync(candidate)
      );
    }

    const candidates = [
      "/opt/homebrew/bin/jaz",
      "/usr/local/bin/jaz"
    ];
    if (this.environment.HOME) {
      candidates.unshift(path.join(this.environment.HOME, ".local", "bin", "jaz"));
    }
    return candidates.filter(
      (candidate, index) =>
        candidates.indexOf(candidate) === index &&
        fs.existsSync(candidate)
    );
  }

  private isExecutableFile(filePath: string): boolean {
    try {
      if (!fs.statSync(filePath).isFile()) {
        return false;
      }
      if (process.platform !== "win32") {
        fs.accessSync(filePath, fs.constants.X_OK);
      }
      return true;
    } catch {
      return false;
    }
  }

  private verifyPathHost(command: string): boolean {
    const result = spawnSync(command, ["--help"], {
      env: this.environment,
      encoding: "utf8",
      timeout: 5000,
      windowsHide: true
    });
    const help = `${result.stdout ?? ""}\n${result.stderr ?? ""}`;
    return !result.error && help.includes("--serve-stdio");
  }

  private verifyPathHostOrThrow(command: string): void {
    if (!this.verifyPathHost(command)) {
      throw new Error(
        "The 'jaz' command on PATH does not support --serve-stdio. " +
        "Set jaz.binaryPath to the .NET JAZ CLI or install the VS Code extension with its bundled host."
      );
    }
  }

  private handleStdoutChunk(chunk: string): void {
    this.stdoutBuffer += chunk;
    let newlineIndex = this.stdoutBuffer.indexOf("\n");
    while (newlineIndex >= 0) {
      const rawLine = this.stdoutBuffer.slice(0, newlineIndex).trim();
      this.stdoutBuffer = this.stdoutBuffer.slice(newlineIndex + 1);
      newlineIndex = this.stdoutBuffer.indexOf("\n");

      if (rawLine.length === 0) {
        continue;
      }

      let message: StdioStdoutMessage;
      try {
        message = JSON.parse(rawLine) as StdioStdoutMessage;
      } catch (err) {
        this.logger.error(`Malformed NDJSON from JAZ host: ${redactRequired(rawLine, Array.from(this.secrets))} (${String(err)})`);
        continue;
      }

      if (message.type === "event") {
        const safeEvent = redactTraceEvent(message, Array.from(this.secrets));
        this.logger.logTraceEvent(safeEvent);
        this.traceEmitter.fire(safeEvent);
        continue;
      }

      if (message.type === "host_request") {
        void this.handleHostRequest(message);
        continue;
      }

      const id = message.id;
      const entry = this.pending.get(id);
      if (!entry) {
        continue;
      }
      this.pending.delete(id);
      if (message.error) {
        entry.reject(new Error(`${message.error.code}: ${message.error.message}`));
      } else {
        entry.resolve(message.result);
      }
    }
  }

  private async handleHostRequest(request: StdioHostRequestMessage): Promise<void> {
    if (request.method !== "lm_complete" || !request.params) {
      this.writeHostResponse({
        type: "host_response",
        id: request.id,
        error: { code: "method_not_found", message: `Unsupported host request '${request.method}'.` }
      });
      return;
    }

    try {
      const result = await this.completeWithVsCodeLm(request.params);
      this.writeHostResponse({
        type: "host_response",
        id: request.id,
        result
      });
    } catch (error) {
      this.writeHostResponse({
        type: "host_response",
        id: request.id,
        error: classifyLmError(error)
      });
    }
  }

  private async completeWithVsCodeLm(params: LmCompleteParams): Promise<LmCompleteResult> {
    const scopedModel = params.requestId
      ? this.scopedChatModelsByRequestId.get(params.requestId)
      : undefined;
    const model = scopedModel ?? await this.selectLanguageModel(params.model);
    const messages = params.messages.map((msg) => {
      if (msg.role === "assistant") {
        return vscode.LanguageModelChatMessage.Assistant(msg.content);
      }
      if (msg.role === "system") {
        return vscode.LanguageModelChatMessage.User(`[System Instructions]\n${msg.content}`);
      }
      return vscode.LanguageModelChatMessage.User(msg.content);
    });

    const cts = new vscode.CancellationTokenSource();
    if (params.requestId) {
      this.activeLmCts.set(params.requestId, cts);
    }
    try {
      const response = await model.sendRequest(
        messages,
        { justification: "JAZ agent reasoning and C# REPL code generation." },
        cts.token
      );
      let content = "";
      for await (const fragment of response.text) {
        content += fragment;
      }

      let promptTokens: number | undefined;
      let completionTokens: number | undefined;
      try {
        const counts = await Promise.all(messages.map((m) => model.countTokens(m, cts.token)));
        promptTokens = counts.reduce((sum, n) => sum + n, 0);
        completionTokens = await model.countTokens(content, cts.token);
      } catch {
        // Token counting is best-effort across model providers.
      }

      return {
        content: unwrapCodeFence(content),
        model: model.id,
        promptTokens,
        completionTokens
      };
    } finally {
      if (params.requestId && this.activeLmCts.get(params.requestId) === cts) {
        this.activeLmCts.delete(params.requestId);
      }
      cts.dispose();
    }
  }

  private async selectLanguageModel(requestedModel?: string): Promise<vscode.LanguageModelChat> {
    return selectAvailableLanguageModel(
      requestedModel,
      (selector) => vscode.lm.selectChatModels(selector),
      (message) => vscode.LanguageModelError.NotFound(message)
    );
  }

  private sendCancellableRequest<T>(
    id: string,
    method: string,
    params: unknown,
    token?: vscode.CancellationToken
  ): Promise<T> {
    let cancellationSub: vscode.Disposable | undefined;
    if (token) {
      if (token.isCancellationRequested) {
        return Promise.reject(new Error("cancelled: Request was cancelled before dispatch."));
      }
      cancellationSub = token.onCancellationRequested(() => {
        void this.cancel(id).catch(() => {});
      });
    }

    return this.sendRequestWithId<T>(id, method, params).finally(() => {
      cancellationSub?.dispose();
    });
  }

  private sendRequest<T>(method: string, params?: unknown): Promise<T> {
    const id = this.nextRequestId();
    return this.sendRequestWithId<T>(id, method, params);
  }

  private nextRequestId(): string {
    return `req-${++this.requestCounter}`;
  }

  private sendRequestWithId<T>(id: string, method: string, params?: unknown): Promise<T> {
    const child = this.child;
    if (!child || child.exitCode !== null || child.killed) {
      return Promise.reject(new Error("JAZ stdio host is not running."));
    }

    return new Promise<T>((resolve, reject) => {
      this.pending.set(id, {
        resolve: (value) => resolve(value as T),
        reject
      });
      const payload = params === undefined ? { id, method } : { id, method, params };
      child.stdin.write(`${JSON.stringify(payload)}\n`, (err) => {
        if (err) {
          this.pending.delete(id);
          reject(err);
        }
      });
    });
  }

  private writeHostResponse(response: StdioHostResponseMessage): void {
    const child = this.child;
    if (!child || child.exitCode !== null || child.killed) {
      return;
    }
    child.stdin.write(`${JSON.stringify(response)}\n`);
  }

  private async stopChild(): Promise<void> {
    const child = this.child;
    if (!child) {
      return;
    }
    this.child = undefined;
    this.startPromise = undefined;

    try {
      if (child.exitCode === null && !child.killed) {
        const shutdownId = this.nextRequestId();
        await Promise.race([
          new Promise<void>((resolve) => {
            this.pending.set(shutdownId, {
              resolve: () => resolve(),
              reject: () => resolve()
            });
            child.stdin.write(`${JSON.stringify({ id: shutdownId, method: "shutdown" })}\n`, () => {});
          }),
          new Promise<void>((resolve) => setTimeout(resolve, 1500))
        ]);
      }
    } catch {
      // Fall through to SIGTERM cleanup.
    }

    try {
      child.stdin.end();
      if (child.exitCode === null && !child.killed) {
        child.kill("SIGTERM");
      }
    } catch {
      // Process already exited.
    }
  }

  private rejectAllPending(error: Error): void {
    for (const [id, entry] of this.pending.entries()) {
      this.pending.delete(id);
      entry.reject(error);
    }
  }
}

function classifyLmError(error: unknown): StdioError {
  if (error instanceof vscode.LanguageModelError) {
    const code = error.code.toLowerCase();
    if (code.includes("nopermissions")) {
      return { code: "permission_denied", message: error.message };
    }
    if (code.includes("notfound")) {
      return { code: "not_found", message: error.message };
    }
    if (code.includes("blocked")) {
      return { code: "content_policy", message: error.message };
    }
    return { code: "server", message: error.message };
  }
  if (error instanceof Error) {
    if (error.name === "AbortError" || error.message.toLowerCase().includes("cancel")) {
      return { code: "cancelled", message: error.message };
    }
    return { code: "server", message: error.message };
  }
  return { code: "server", message: String(error) };
}
