/**
 * 聊天侧栏 WebviewViewProvider。
 *
 * 职责：
 *  - 渲染 webview（HTML/JS 在 media/ 下，通过 CSP + nonce 安全加载）；
 *  - 承接 UI ->扩展 的消息（用户输入、审批结果、取消、新建会话）；
 *  - 把 agent-core 的 AgentEvent 转发给 webview 做实时渲染；
 *  - 管理单轮任务的 AbortController 与工具审批的 Promise 解析。
 *
 * 这里刻意不用官方 Chat API（vscode.lm / chat），完全自绘 webview，
 * 从而不受 proposed API 与 Copilot 绑定的限制——这是 Cline/Continue 等
 * 第三方 agent 扩展的通行做法。
 */

import * as vscode from "vscode";
import * as path from "node:path";
import { createHash } from "node:crypto";
import {
  AgentRunner,
  ToolRegistry,
  buildSystemPrompt,
} from "@ezcode/agent-core";
import { createProvider } from "@ezcode/llm";
import type {
  AgentEvent,
  Message,
  ProviderConfig,
  ToolCallBlock,
} from "@ezcode/shared";
import { fileTools } from "./tools/file-tools.js";
import { shellTools } from "./tools/shell-tool.js";
import { searchTools } from "./tools/search-tool.js";
import { createKnowledgeTools } from "./tools/knowledge-tool.js";
import { DiffPreview } from "./diff-preview.js";
import { SessionStore, type Session } from "./session-store.js";
import { CheckpointManager } from "./checkpoint-manager.js";
import { ShadowGit } from "./shadow-git.js";
import type { KnowledgeManager } from "./knowledge-manager.js";

/**
 * 附加到对话的上下文引用。
 * - file：整个文件，内容在发送时由扩展侧读取；
 * - selection：编辑器里选中的代码片段，文本随附件一起带上。
 */
type ContextRef =
  | { kind: "file"; path: string }
  | {
      kind: "selection";
      path: string;
      startLine: number;
      endLine: number;
      text: string;
    };

/** 会话列表项（发给 UI 用于渲染会话下拉）。 */
interface SessionSummary {
  id: string;
  title: string;
  updatedAt: number;
  active: boolean;
}

/** UI -> 扩展 的消息协议。 */
type InboundMessage =
  | { type: "send"; text: string; contexts?: ContextRef[] }
  | { type: "approve"; callId: string; approved: boolean }
  | { type: "cancel" }
  | { type: "new-chat" }
  | { type: "pick-file" }
  | { type: "switch-session"; id: string }
  | { type: "delete-session"; id: string }
  | { type: "list-sessions" }
  | { type: "ready" }
  // 消息级操作：重新生成最后一轮回答 / 编辑第 index 条用户消息并重发。
  | { type: "regenerate" }
  | { type: "edit-resend"; index: number; text: string }
  // 回滚到第 index 条用户回合之前（还原文件改动 + 截断对话历史）。
  | { type: "restore-checkpoint"; index: number }
  // 知识库管理面板相关。
  | { type: "knowledge-request-stats" }
  | { type: "knowledge-add" }
  | { type: "knowledge-rebuild" }
  | { type: "knowledge-clear" }
  | { type: "knowledge-remove-doc"; docId: string }
  | { type: "toggle-knowledge"; enabled: boolean };

/** 扩展 -> UI 的消息协议（AgentEvent 直接透传，另加几种控制消息）。 */
type OutboundMessage =
  | { type: "agent-event"; event: AgentEvent }
  | { type: "approval-request"; callId: string; toolName: string; args: string }
  | { type: "ready-state"; configured: boolean; model: string }
  | { type: "user-echo"; text: string }
  | { type: "context-added"; context: ContextRef }
  | { type: "sessions"; list: SessionSummary[] }
  | { type: "load-history"; messages: HistoryMessage[] }
  | { type: "active-file"; path?: string; inWorkspace?: boolean }
  | { type: "knowledge-stats"; stats: KnowledgeStatsView }
  // 有文件改动、可回滚的用户回合 index 集合（UI 据此挂"恢复"按钮）。
  | { type: "checkpoints"; indices: number[] }
  // 回滚后把该回合用户输入回填到输入框，方便修改后重发。
  | { type: "fill-input"; text: string };

/** 发给 UI 的知识库概况视图。 */
interface KnowledgeStatsView {
  available: boolean;
  docs: string[];
  chunkCount: number;
  mode: "vector" | "keyword";
  model?: string;
}

/** 回放给 UI 的历史消息（简化视图，只含渲染所需字段）。 */
interface HistoryMessage {
  role: "user" | "assistant" | "tool";
  text: string;
}

/** 会话列表项（供侧栏下拉展示）。 */
interface SessionSummary {
  id: string;
  title: string;
  updatedAt: number;
  active: boolean;
}

export class ChatPanelProvider implements vscode.WebviewViewProvider {
  public static readonly viewId = "ezcode.chat";

  private view?: vscode.WebviewView;
  private runner?: AgentRunner;
  private abortController?: AbortController;
  /** 待解决的工具审批：callId -> resolve。 */
  private readonly pendingApprovals = new Map<string, (ok: boolean) => void>();
  /** 写文件 diff 预览器。 */
  private readonly diffPreview: DiffPreview;
  /** 当前工作区根目录，供审批时定位 diff 文件；无工作区时 undefined。 */
  private workspaceRoot?: string;
  /** 会话存储（按工作区隔离持久化）。 */
  private readonly sessionStore: SessionStore;
  /** 检查点存储（回滚文件改动 + 对话历史）。 */
  private readonly checkpoints: CheckpointManager;
  /**
   * 影子 git（当前工作区）。可用时检查点走整树快照回滚，覆盖任意来源的
   * 文件改动（含 shell 脚本、构建产物）。git 不可用时为 undefined，
   * 检查点退回逐文件快照。ensureRunner 里按工作区惰性实例化。
   */
  private shadowGit?: ShadowGit;
  /** shadowGit 是否已探测/初始化（ensureInit 结果缓存在 ShadowGit 内，这里记是否绑定过当前工作区）。 */
  private shadowGitRoot?: string;
  /**
   * 本轮任务的检查点 id。回合开始时创建，供 write_file 审批通过后写盘前
   * 捕获"改动前内容"记入其中。回合结束不清（下轮开始会新建/复用）。
   */
  private currentCheckpointId?: string;
  /** 当前活动会话 id。 */
  private currentSessionId?: string;
  /**
   * 当前活动编辑器的文件，供 agent 感知"用户正在看哪个文件"。
   * 覆盖工作区内外的真实文件：
   *  - inWorkspace 内：display 为相对路径，agent 用 read_file 按需读；
   *  - inWorkspace 外：read_file 读不到，发送时由扩展侧直接读内容注入。
   */
  private activeFile?: {
    /** 展示/提示用的路径（工作区内为相对路径，工作区外为绝对路径）。 */
    display: string;
    /** 磁盘绝对路径，用于工作区外文件读内容。 */
    absPath: string;
    /** 是否在工作区内。 */
    inWorkspace: boolean;
  };
  /**
   * 本会话中"已经注入过当前文件提示"的文件绝对路径。
   * 用于避免同一文件在每条消息里被反复注入——只在切换到某文件后的
   * 第一条消息告知 agent 一次，之后除非切到别的文件才再注入。
   * 切换/新建会话时重置。
   */
  private lastInjectedActiveFile?: string;
  /**
   * 是否在每轮发送前，用用户输入自动检索知识库并把命中片段注入 prompt
   * （@知识库 主动引用）。默认开启；关闭后知识库仅由 agent 主动调
   * search_knowledge 工具使用。由 UI 开关控制。
   */
  private knowledgeAutoRetrieval = true;

  constructor(
    private readonly context: vscode.ExtensionContext,
    private readonly knowledge: KnowledgeManager
  ) {
    this.diffPreview = new DiffPreview(context);
    this.sessionStore = new SessionStore(context.workspaceState);
    this.checkpoints = new CheckpointManager(context.workspaceState);
    // 知识库内容变更（索引/删除/清空/换模型）时刷新管理面板。
    this.knowledge.onDidChange(
      () => void this.sendKnowledgeStats(),
      undefined,
      context.subscriptions
    );
    // 追踪活动编辑器：用户切换/打开文件时，把"当前文件"告知 UI 并记录，
    // 发送消息时作为轻量提示带给 agent（不自动读全文，让 agent 按需 read_file）。
    vscode.window.onDidChangeActiveTextEditor(
      (editor) => this.updateActiveFile(editor),
      undefined,
      context.subscriptions
    );
    // 配置一旦变更（如填入 API Key），作废已缓存的 runner，
    // 下次发送时用最新配置重建，避免"改了配置却仍用旧值"的问题。
    vscode.workspace.onDidChangeConfiguration(
      (e) => {
        if (
          e.affectsConfiguration("ezcode.provider") ||
          e.affectsConfiguration("ezcode.agent")
        ) {
          this.resetRunner();
          void this.sendReadyState();
        }
      },
      undefined,
      context.subscriptions
    );
  }

  resolveWebviewView(webviewView: vscode.WebviewView): void {
    this.view = webviewView;
    const webview = webviewView.webview;

    webview.options = {
      enableScripts: true,
      localResourceRoots: [
        vscode.Uri.file(path.join(this.context.extensionPath, "media")),
      ],
    };

    webview.html = this.renderHtml(webview);

    webview.onDidReceiveMessage((msg: InboundMessage) =>
      this.handleMessage(msg)
    );
  }

  /** 命令面板"新建对话"入口：新建会话并切过去。 */
  public startNewChat(): void {
    const session = this.sessionStore.create();
    this.currentSessionId = session.id;
    this.resetRunner();
    this.post({ type: "load-history", messages: [] });
    this.sendSessions();
    void this.sendReadyState();
  }

  private async handleMessage(msg: InboundMessage): Promise<void> {
    switch (msg.type) {
      case "ready":
        await this.onReady();
        break;
      case "send":
        await this.onSend(msg.text, msg.contexts ?? []);
        break;
      case "regenerate":
        await this.onRegenerate();
        break;
      case "edit-resend":
        await this.onEditResend(msg.index, msg.text);
        break;
      case "pick-file":
        await this.pickFile();
        break;
      case "approve": {
        const resolve = this.pendingApprovals.get(msg.callId);
        if (resolve) {
          this.pendingApprovals.delete(msg.callId);
          resolve(msg.approved);
        }
        break;
      }
      case "cancel":
        this.abortController?.abort();
        break;
      case "new-chat":
        this.startNewChat();
        break;
      case "list-sessions":
        this.sendSessions();
        break;
      case "switch-session":
        this.switchSession(msg.id);
        break;
      case "delete-session":
        this.deleteSession(msg.id);
        break;
      case "knowledge-request-stats":
        await this.sendKnowledgeStats();
        break;
      case "knowledge-add":
        await vscode.commands.executeCommand("ezcode.addToKnowledge");
        break;
      case "knowledge-rebuild":
        await vscode.commands.executeCommand("ezcode.rebuildKnowledge");
        break;
      case "knowledge-clear":
        await vscode.commands.executeCommand("ezcode.clearKnowledge");
        break;
      case "knowledge-remove-doc":
        await this.removeKnowledgeDoc(msg.docId);
        break;
      case "toggle-knowledge":
        this.knowledgeAutoRetrieval = msg.enabled;
        break;
      case "restore-checkpoint":
        await this.onRestoreCheckpoint(msg.index);
        break;
    }
  }

  /** 推送知识库概况给 UI 管理面板。 */
  private async sendKnowledgeStats(): Promise<void> {
    const stats = await this.knowledge.stats();
    this.post({ type: "knowledge-stats", stats });
  }

  /** 删除单个已索引文档，成功后刷新面板。 */
  private async removeKnowledgeDoc(docId: string): Promise<void> {
    const removed = await this.knowledge.removeDoc(docId);
    if (removed > 0) {
      void vscode.window.showInformationMessage(
        `已从知识库移除 ${docId}（${removed} 个片段）。`
      );
    }
    // onDidChange 会触发刷新；这里再兜底推一次，确保 UI 即时更新。
    await this.sendKnowledgeStats();
  }

  /** webview 就绪：恢复最近会话（无则建新），发就绪状态与会话列表。 */
  private async onReady(): Promise<void> {
    if (!this.currentSessionId) {
      const list = this.sessionStore.list();
      const session = list[0] ?? this.sessionStore.create();
      this.currentSessionId = session.id;
    }
    this.replayCurrentHistory();
    this.sendSessions();
    await this.sendReadyState();
    // 把当前活动编辑器的文件同步给 UI（webview 首次加载时）。
    this.updateActiveFile(vscode.window.activeTextEditor);
    // 首次加载时同步知识库概况给管理面板。
    await this.sendKnowledgeStats();
  }

  /** 切换到指定会话：保存当前、加载目标、重放历史。 */
  private switchSession(id: string): void {
    if (id === this.currentSessionId) return;
    this.currentSessionId = id;
    this.resetRunner();
    this.replayCurrentHistory();
    this.sendSessions();
  }

  /** 删除会话；若删的是当前会话，回退到最近的或新建。 */
  private deleteSession(id: string): void {
    this.sessionStore.delete(id);
    // 会话删除，连带清掉它的检查点（文件快照不再有意义）。
    this.checkpoints.clearSession(id);
    if (id === this.currentSessionId) {
      const list = this.sessionStore.list();
      const next = list[0] ?? this.sessionStore.create();
      this.currentSessionId = next.id;
      this.resetRunner();
      this.replayCurrentHistory();
    }
    this.sendSessions();
  }

  /** 把当前会话的持久化历史回放给 UI 渲染。 */
  private replayCurrentHistory(): void {
    const session = this.currentSessionId
      ? this.sessionStore.get(this.currentSessionId)
      : undefined;
    const messages: HistoryMessage[] = (session?.messages ?? [])
      .filter((m) => m.role !== "tool")
      .map((m) => ({
        role: m.role as HistoryMessage["role"],
        text: m.content
          .filter((b): b is { type: "text"; text: string } => b.type === "text")
          .map((b) => b.text)
          .join(""),
      }))
      .filter((m) => m.text.length > 0);
    this.post({ type: "load-history", messages });
    // 历史重放后同步该会话的检查点，让"恢复到此处"按钮挂到正确的消息上。
    this.sendCheckpoints();
  }

  /** 确保存在当前会话，返回其持久化对象（供注入历史）。 */
  private ensureCurrentSession(): Session {
    if (this.currentSessionId) {
      const existing = this.sessionStore.get(this.currentSessionId);
      if (existing) return existing;
    }
    const list = this.sessionStore.list();
    const session = list[0] ?? this.sessionStore.create();
    this.currentSessionId = session.id;
    return session;
  }

  /** 推送会话列表给 UI。 */
  private sendSessions(): void {
    const list: SessionSummary[] = this.sessionStore.list().map((s) => ({
      id: s.id,
      title: s.title,
      updatedAt: s.updatedAt,
      active: s.id === this.currentSessionId,
    }));
    this.post({ type: "sessions", list });
  }

  /** 读取配置，构造供应商与 agent runner（惰性，首次发送时建立）。 */
  private ensureRunner(): AgentRunner | undefined {
    if (this.runner) return this.runner;

    const cfg = vscode.workspace.getConfiguration("ezcode");
    const type = cfg.get<string>("provider.type", "openai-compatible");
    const baseUrl = cfg.get<string>(
      "provider.baseUrl",
      "https://api.openai.com/v1"
    );
    const apiKey = cfg.get<string>("provider.apiKey", "");
    const model = cfg.get<string>("provider.model", "gpt-4o-mini");
    const maxSteps = cfg.get<number>("agent.maxSteps", 25);

    // 工作区守卫：必须先打开一个文件夹，否则文件类工具会误把
    // VS Code 安装目录当成工作区。明确提示用户，而非静默 fallback。
    const workspaceRoot = vscode.workspace.workspaceFolders?.[0]?.uri.fsPath;
    if (!workspaceRoot) {
      void vscode.window.showWarningMessage(
        "EZCode 需要先打开一个文件夹作为工作区。请通过「文件 → 打开文件夹」打开你的项目后再试。"
      );
      this.post({
        type: "agent-event",
        event: {
          type: "status",
          status: "error",
          detail:
            "未打开工作区文件夹。请「文件 → 打开文件夹」打开项目后重试——否则我无法定位你的文件。",
        },
      });
      return undefined;
    }
    this.workspaceRoot = workspaceRoot;

    // 影子 git：git-dir 放扩展全局存储（按工作区路径哈希隔离），work-tree
    // 指向真实工作区。与用户自己的 .git 完全隔离。切换工作区才重建。
    if (this.shadowGitRoot !== workspaceRoot) {
      const hash = createHash("sha256")
        .update(workspaceRoot)
        .digest("hex")
        .slice(0, 16);
      const gitDir = path.join(
        this.context.globalStorageUri.fsPath,
        "shadow-git",
        hash
      );
      this.shadowGit = new ShadowGit(gitDir, workspaceRoot);
      this.shadowGitRoot = workspaceRoot;
    }

    const providerConfig: ProviderConfig = {
      id: "default",
      type: type as ProviderConfig["type"],
      name: type,
      apiKey: apiKey || undefined,
      baseUrl,
      models: [model],
    };

    let provider;
    try {
      provider = createProvider(providerConfig);
    } catch (err) {
      void vscode.window.showErrorMessage(
        `EZCode 供应商配置有误：${err instanceof Error ? err.message : String(err)}`
      );
      return undefined;
    }

    // 注册工具。含知识库检索工具（依赖 KnowledgeManager，用工厂注入）。
    const registry = new ToolRegistry();
    for (const { tool, risk } of [
      ...fileTools,
      ...shellTools,
      ...searchTools,
      ...createKnowledgeTools(this.knowledge),
    ]) {
      registry.register(tool, risk);
    }

    const systemPrompt = buildSystemPrompt({
      workspaceRoot,
      platform: process.platform,
      toolNames: registry.definitions().map((d) => d.name),
    });

    // 确保有一个当前会话，并把它已有的历史注入 runner，实现「续聊」。
    const session = this.ensureCurrentSession();

    this.runner = new AgentRunner({
      provider,
      registry,
      model,
      systemPrompt,
      maxSteps,
      workspaceRoot,
      initialHistory: session.messages,
      onEvent: (event) => this.post({ type: "agent-event", event }),
      onApproval: (call) => this.requestApproval(call),
      autoApprove: (call) => this.shouldAutoApprove(call),
    });

    return this.runner;
  }

  private async onSend(text: string, contexts: ContextRef[]): Promise<void> {
    const trimmed = text.trim();
    if (trimmed.length === 0 && contexts.length === 0) return;

    const runner = this.ensureRunner();
    if (!runner) return;

    // UI 上只回显用户输入的文字；附带的上下文以简短标记提示。
    const echoSuffix =
      contexts.length > 0
        ? `\n\n[附带上下文：${contexts
            .map((c) =>
              c.kind === "selection"
                ? `${c.path}:${c.startLine}-${c.endLine}`
                : c.path
            )
            .join("、")}]`
        : "";
    this.post({ type: "user-echo", text: trimmed + echoSuffix });

    // 把上下文拼进真正发给模型的文本：文件内容在扩展侧读取，
    // selection 文本已随消息带上，避免让 agent 再去搜。
    const contextBlock = await this.buildContextBlock(contexts);

    // 当前文件感知：让 agent 知道"用户现在看的是哪个文件"。
    //  - 工作区内：给轻量路径提示，agent 需要时自行 read_file（不塞全文，省上下文）；
    //  - 工作区外：read_file 有越界防护读不到，故由扩展侧直接读内容注入，并注明在工作区外。
    // 若该文件已作为显式上下文附上，则不重复。
    const activeHint = await this.buildActiveFileHint(contexts);

    // @知识库 主动引用：开启时用用户输入检索知识库，把命中片段注入 prompt，
    // 让 agent 无需先调 search_knowledge 就能看到相关背景。
    const knowledgeHint = await this.buildKnowledgeHint(trimmed);

    const fullInput = [activeHint, knowledgeHint, contextBlock, trimmed]
      .filter((s) => s.length > 0)
      .join("\n\n");

    // 回合开始：为即将发送的这条 user 消息开一个检查点。它的 index =
    // 当前历史里已有的 user 消息条数（新消息追加在末尾）。label 用回显文本，
    // 供回滚时回填输入框。
    await this.beginTurnCheckpoint(this.countUserMessages(runner), trimmed);

    await this.runTurn((signal) => runner.run(fullInput, signal));
  }

  /** 数当前 runner 历史里的 user 消息条数（= 下一条 user 消息的 index）。 */
  private countUserMessages(runner: AgentRunner): number {
    return runner.getHistory().filter((m) => m.role === "user").length;
  }

  /**
   * 为一个用户回合开检查点。仅在有会话与工作区时记录。
   * 记住 checkpoint id，供本回合内 write_file 审批通过后捕获"改动前内容"。
   *
   * 影子 git 可用时，先把当前整树提交成"回合开始前"快照，哈希存进检查点，
   * 回滚即 reset 到此 commit（覆盖 shell/构建产物等任意改动）。git 不可用时
   * commit 为 undefined，退回逐文件 write_file 快照。
   */
  private async beginTurnCheckpoint(
    userIndex: number,
    label: string
  ): Promise<void> {
    if (!this.currentSessionId) {
      this.currentCheckpointId = undefined;
      return;
    }
    let commit: string | undefined;
    if (this.shadowGit) {
      try {
        if (await this.shadowGit.ensureInit()) {
          commit = await this.shadowGit.commit(
            `checkpoint u${userIndex}: ${label.slice(0, 60)}`
          );
        }
      } catch {
        // 影子 git 异常不阻断对话——退回逐文件快照。
        commit = undefined;
      }
    }
    this.currentCheckpointId = this.checkpoints.beginCheckpoint(
      this.currentSessionId,
      userIndex,
      label,
      commit
    );
  }

  /**
   * 重新生成最后一轮回答：让 runner 丢弃最后一条 user 之后的产物，用同一
   * 输入重跑。UI 侧已先移除最后一条 assistant 气泡，这里只驱动后端。
   */
  private async onRegenerate(): Promise<void> {
    const runner = this.ensureRunner();
    if (!runner) return;
    // 复用当前回合已有的检查点（regenerate 不新增 user 消息，仍是同一回合）。
    // 这样重跑里新的 write_file 继续记入该检查点，first-touch 保留最早的 before。
    this.currentCheckpointId = this.currentSessionId
      ? this.checkpoints.lastCheckpointId(this.currentSessionId)
      : undefined;
    await this.runTurn((signal) => runner.regenerate(signal));
  }

  /**
   * 编辑并重发第 index 条用户消息：截断该 user 消息及其之后的全部历史，
   * 用新文本作为一轮新输入重跑。UI 侧已同步截断视图。
   * 注意：编辑重发不重建上下文附件/当前文件提示——把编辑后的纯文本直接
   * 作为输入（保持"所见即所发"，避免旧附件语义错位）。
   */
  private async onEditResend(index: number, text: string): Promise<void> {
    const trimmed = text.trim();
    if (trimmed.length === 0) return;
    const runner = this.ensureRunner();
    if (!runner) return;
    // 截断到第 index 条 user 之前；越界则放弃（历史已变，避免错乱）。
    if (!runner.truncateBeforeUser(index)) return;
    // 在 index 处新建检查点：beginCheckpoint 会丢弃 index 及之后的旧检查点
    // （时间线分叉）；影子 git 可用时同时打整树快照。
    await this.beginTurnCheckpoint(index, trimmed);
    await this.runTurn((signal) => runner.run(trimmed, signal));
  }

  /**
   * 驱动一轮 agent 任务的公共外壳：建 AbortController、执行、错误转状态事件、
   * 收尾持久化。send / regenerate / edit-resend 共用，避免三处重复。
   */
  private async runTurn(
    exec: (signal: AbortSignal) => Promise<void>
  ): Promise<void> {
    this.abortController = new AbortController();
    try {
      await exec(this.abortController.signal);
    } catch (err) {
      this.post({
        type: "agent-event",
        event: {
          type: "status",
          status: "error",
          detail: err instanceof Error ? err.message : String(err),
        },
      });
    } finally {
      // 一轮结束（无论成功/出错/取消）都持久化历史，避免丢失对话。
      this.persistCurrentSession();
      // 影子 git 后端：用 git diff 判定本回合到底改没改文件，写回检查点，
      // 决定 UI 是否给该回合挂"恢复到此处"按钮（逐文件后端由 mutations 判定）。
      await this.finalizeTurnCheckpoint();
      // 把最新的检查点索引集推给 UI（本回合若有文件改动，会多出一个可恢复点）。
      this.sendCheckpoints();
    }
  }

  /**
   * 回合结束的收尾（影子 git 后端专用）：把该检查点回合内工作区相对其
   * "开始前" commit 的实际改动情况写回。这样 shell 脚本、构建产物等
   * write_file 之外的改动也能被检查点识别到。逐文件后端无 commit，跳过。
   */
  private async finalizeTurnCheckpoint(): Promise<void> {
    if (!this.currentSessionId || !this.currentCheckpointId || !this.shadowGit) {
      return;
    }
    const commit = this.checkpoints.getCommit(
      this.currentSessionId,
      this.currentCheckpointId
    );
    if (!commit) return; // 该回合没走影子 git（git 不可用），交给逐文件 mutations。
    try {
      const changed = await this.shadowGit.changedSince(commit);
      this.checkpoints.markHasChanges(
        this.currentSessionId,
        this.currentCheckpointId,
        changed.length > 0
      );
    } catch {
      // 判定失败时不标记，宁可少挂一个恢复点也不误报。
    }
  }

  /** 把"有文件改动的用户回合 index 集"推给 UI，用于挂恢复按钮。 */
  private sendCheckpoints(): void {
    if (!this.currentSessionId) {
      this.post({ type: "checkpoints", indices: [] });
      return;
    }
    this.post({
      type: "checkpoints",
      indices: this.checkpoints.list(this.currentSessionId),
    });
  }

  /**
   * 恢复到某个用户回合：先弹原生确认（破坏性操作护栏），确认后还原文件、
   * 截断对话历史、丢弃该点及之后的检查点，并把该回合输入回填输入框。
   */
  private async onRestoreCheckpoint(index: number): Promise<void> {
    if (!this.currentSessionId || !this.workspaceRoot) return;
    const choice = await vscode.window.showWarningMessage(
      "恢复到此处将撤销这之后的对话，并把工作区文件还原到该回合开始前的状态（含 agent 造成的所有改动）。此操作不可撤销，确定继续？",
      { modal: true },
      "恢复"
    );
    if (choice !== "恢复") return;

    const result = await this.checkpoints.restore(
      this.currentSessionId,
      this.workspaceRoot,
      index,
      this.shadowGit
    );
    if (!result) return;

    // 对话历史回退到该 user 消息之前（与文件回退时间线对齐）。
    const runner = this.ensureRunner();
    if (runner) runner.truncateBeforeUser(index);
    this.persistCurrentSession();
    // 重放截断后的历史，刷新检查点索引集，把该回合输入回填输入框。
    this.replayCurrentHistory();
    this.sendCheckpoints();
    this.post({ type: "fill-input", text: result.userText });

    void vscode.window.showInformationMessage(
      result.files.length > 0
        ? `已恢复 ${result.files.length} 个文件到该回合开始前的状态。`
        : "已回退对话到该回合（无文件改动需还原）。"
    );
  }

  /**
   * 构造"当前文件"提示文本。
   *  - 无活动文件、已作为显式上下文附上、或本会话已注入过同一文件 → 返回空串；
   *  - 工作区内 → 仅给路径提示，让 agent 按需 read_file；
   *  - 工作区外 → read_file 越界读不到，扩展侧直接读内容注入（带长度上限），并注明。
   *
   * 去重是关键：同一文件只在切换到它之后的第一条消息注入一次，避免每条
   * 消息都重复贴（尤其工作区外文件会重复塞全文，让 agent 困惑"你怎么一直贴"）。
   */
  private async buildActiveFileHint(contexts: ContextRef[]): Promise<string> {
    const active = this.activeFile;
    if (!active) return "";
    // 已被 @文件 / 选区 显式引用则不重复。
    const referenced = contexts.some((c) => c.path === active.display);
    if (referenced) return "";
    // 本会话已注入过同一文件 → 不重复告知，agent 已知晓。
    if (this.lastInjectedActiveFile === active.absPath) return "";
    this.lastInjectedActiveFile = active.absPath;

    if (active.inWorkspace) {
      return `[当前打开的文件：${active.display}（如需其内容，请用 read_file 读取）]`;
    }

    // 工作区外：直接读内容注入。
    try {
      const bytes = await vscode.workspace.fs.readFile(
        vscode.Uri.file(active.absPath)
      );
      let text = Buffer.from(bytes).toString("utf-8");
      const MAX = 40_000;
      if (text.length > MAX) {
        text = `${text.slice(0, MAX)}\n\n[内容过长，已截断，共 ${text.length} 字符]`;
      }
      return `以下是用户当前打开的文件 ${active.display}（位于工作区之外，你无法用 read_file 读取，内容已附在下方；如后续未再提及则视为普通背景信息，不必主动追问）：\n\`\`\`\n${text}\n\`\`\``;
    } catch (err) {
      return `[用户当前打开的文件 ${active.display} 在工作区之外，且读取失败：${
        err instanceof Error ? err.message : String(err)
      }]`;
    }
  }

  /**
   * @知识库 主动引用：用用户输入检索知识库，命中则拼成一段背景注入 prompt。
   *  - 未开启自动检索、查询过短、知识库为空/不可用 → 返回空串；
   *  - 命中片段带出处（文件 + 行号），让 agent 能引用来源、必要时 read_file 看全文。
   * 与 search_knowledge 工具互补：这里是"每轮自动喂料"，工具是"agent 主动查"。
   */
  private async buildKnowledgeHint(query: string): Promise<string> {
    if (!this.knowledgeAutoRetrieval) return "";
    if (query.trim().length < 4) return "";
    try {
      const result = await this.knowledge.search(query, 4);
      if (!result || result.hits.length === 0) return "";
      const modeLabel = result.mode === "vector" ? "语义检索" : "关键词检索";
      const blocks = result.hits.map((hit, i) => {
        const r = hit.record;
        return `【片段 ${i + 1}】来源：${r.docId} 第 ${r.startLine}-${r.endLine} 行\n${r.text}`;
      });
      return `以下是知识库中与本次问题最相关的内容（${modeLabel}自动检索，供参考；如需更多可用 search_knowledge 工具进一步查询）：\n\n${blocks.join("\n\n---\n\n")}`;
    } catch {
      // 检索失败不阻断发送。
      return "";
    }
  }

  /** 把当前 runner 的历史（去掉 system）存回当前会话，并刷新列表。 */
  private persistCurrentSession(): void {
    if (!this.currentSessionId || !this.runner) return;
    const messages = this.runner
      .getHistory()
      .filter((m) => m.role !== "system");
    this.sessionStore.save(this.currentSessionId, messages as Message[]);
    this.sendSessions();
  }

  /** 把上下文引用拼成一段供模型阅读的文本块。 */
  private async buildContextBlock(contexts: ContextRef[]): Promise<string> {
    if (contexts.length === 0) return "";
    const parts: string[] = [];

    for (const ctx of contexts) {
      if (ctx.kind === "selection") {
        parts.push(
          `以下是文件 ${ctx.path} 第 ${ctx.startLine}-${ctx.endLine} 行的选中代码：\n\`\`\`\n${ctx.text}\n\`\`\``
        );
        continue;
      }
      // file：在扩展侧读取内容（webview 无文件系统权限）。
      try {
        const abs = this.workspaceRoot
          ? path.resolve(this.workspaceRoot, ctx.path)
          : ctx.path;
        const bytes = await vscode.workspace.fs.readFile(
          vscode.Uri.file(abs)
        );
        let text = Buffer.from(bytes).toString("utf-8");
        const MAX = 40_000;
        if (text.length > MAX) {
          text = `${text.slice(0, MAX)}\n\n[内容过长，已截断，共 ${text.length} 字符]`;
        }
        parts.push(
          `以下是文件 ${ctx.path} 的完整内容：\n\`\`\`\n${text}\n\`\`\``
        );
      } catch (err) {
        parts.push(
          `（无法读取文件 ${ctx.path}：${
            err instanceof Error ? err.message : String(err)
          }）`
        );
      }
    }

    return parts.join("\n\n");
  }

  /** 打开文件选择器，把选中的文件作为上下文附件回传给 UI。 */
  private async pickFile(): Promise<void> {
    const uris = await vscode.window.showOpenDialog({
      canSelectMany: true,
      openLabel: "作为上下文引用",
      defaultUri: this.workspaceRoot
        ? vscode.Uri.file(this.workspaceRoot)
        : undefined,
    });
    if (!uris || uris.length === 0) return;

    for (const uri of uris) {
      const rel = this.workspaceRoot
        ? path.relative(this.workspaceRoot, uri.fsPath).replace(/\\/g, "/")
        : uri.fsPath;
      this.post({
        type: "context-added",
        context: { kind: "file", path: rel },
      });
    }
  }

  /** 把当前编辑器选区作为上下文附件带入对话（命令入口）。 */
  public addSelectionToChat(): void {
    const editor = vscode.window.activeTextEditor;
    if (!editor || editor.selection.isEmpty) {
      void vscode.window.showInformationMessage(
        "请先在编辑器里选中一段代码，再执行「EZCode: 把选区加入对话」。"
      );
      return;
    }
    const rel = this.workspaceRoot
      ? path
          .relative(this.workspaceRoot, editor.document.uri.fsPath)
          .replace(/\\/g, "/")
      : editor.document.uri.fsPath;
    const sel = editor.selection;
    this.post({
      type: "context-added",
      context: {
        kind: "selection",
        path: rel,
        startLine: sel.start.line + 1,
        endLine: sel.end.line + 1,
        text: editor.document.getText(sel),
      },
    });
    // 顺带把侧栏聚焦过来。
    void vscode.commands.executeCommand("ezcode.chat.focus");
  }

  /**
   * 活动编辑器变化时更新"当前文件"记录并通知 UI。
   * 只记相对工作区的路径；非文件（如输出面板、设置页）或工作区外的文件忽略。
   */
  private updateActiveFile(editor: vscode.TextEditor | undefined): void {
    // 仅处理磁盘上的真实文件（scheme === "file"），排除虚拟文档/输出面板等。
    if (!editor || editor.document.uri.scheme !== "file") {
      if (this.activeFile !== undefined) {
        this.activeFile = undefined;
        this.post({ type: "active-file" });
      }
      return;
    }

    const absPath = editor.document.uri.fsPath;
    const root = vscode.workspace.workspaceFolders?.[0]?.uri.fsPath;
    let inWorkspace = false;
    let display = absPath;
    if (root) {
      const rel = path.relative(root, absPath).replace(/\\/g, "/");
      inWorkspace = rel.length > 0 && !rel.startsWith("..");
      if (inWorkspace) display = rel;
    }

    // 与上一次相同则不重复推送。
    if (this.activeFile?.absPath === absPath) return;
    this.activeFile = { display, absPath, inWorkspace };
    this.post({ type: "active-file", path: display, inWorkspace });
  }

  /**
   * 命令自动放行策略（仅对 run_command 生效）：
   *   1. ezcode.agent.autoApproveCommands=true → 放行全部命令；
   *   2. 否则若命令以白名单 ezcode.agent.allowedCommands 中任一项为前缀 → 放行。
   * 前缀匹配（非子串），去除首尾空白后比较。其他工具（如 write_file）一律不自动放行。
   * 返回 true 时 agent-core 会跳过人工审批、卡片直接进执行态；确认框仍是兜底路径。
   */
  private shouldAutoApprove(call: ToolCallBlock): boolean {
    if (call.name !== "run_command") return false;
    const command = String(call.arguments.command ?? "").trim();
    if (command.length === 0) return false;

    const cfg = vscode.workspace.getConfiguration("ezcode");
    if (cfg.get<boolean>("agent.autoApproveCommands", false)) return true;

    const allowed = cfg.get<string[]>("agent.allowedCommands", []);
    if (!Array.isArray(allowed)) return false;
    return allowed.some((prefix) => {
      const p = String(prefix ?? "").trim();
      return p.length > 0 && command.startsWith(p);
    });
  }

  /** 工具审批：向 UI 发请求，等待用户点按钮后 resolve。 */
  private async requestApproval(call: ToolCallBlock): Promise<boolean> {
    // write_file 特别处理：先打开原生 diff 预览，让用户看清将要写入的改动。
    if (call.name === "write_file" && this.workspaceRoot) {
      const relPath = String(call.arguments.path ?? "");
      const content = String(call.arguments.content ?? "");
      if (relPath.length > 0) {
        try {
          await this.diffPreview.show(this.workspaceRoot, relPath, content);
        } catch {
          // diff 打开失败不阻断审批，退回纯参数展示。
        }
      }
    }

    this.post({
      type: "approval-request",
      callId: call.id,
      toolName: call.name,
      args: JSON.stringify(call.arguments, null, 2),
    });

    const approved = await new Promise<boolean>((resolve) => {
      this.pendingApprovals.set(call.id, resolve);
    });

    // 审批结束，清理 diff 预览的虚拟内容。
    if (call.name === "write_file") {
      void this.diffPreview.close();
    }

    // write_file 审批通过 → 在 agent-core 真正写盘前捕获"改动前内容"记入
    // 当前回合的检查点。此刻磁盘仍是旧内容（工具执行发生在本函数返回 true 之后），
    // 正是捕获时机。仅在有会话/工作区/当前检查点时记录。
    if (
      approved &&
      call.name === "write_file" &&
      this.workspaceRoot &&
      this.currentSessionId &&
      this.currentCheckpointId
    ) {
      const relPath = String(call.arguments.path ?? "");
      if (relPath.length > 0) {
        await this.checkpoints.captureBefore(
          this.currentSessionId,
          this.currentCheckpointId,
          this.workspaceRoot,
          relPath
        );
      }
    }
    return approved;
  }

  private resetRunner(): void {
    this.abortController?.abort();
    this.abortController = undefined;
    this.runner = undefined;
    // 换会话/新建会话时，"当前文件"要重新注入一次（历史清空了）。
    this.lastInjectedActiveFile = undefined;
    for (const resolve of this.pendingApprovals.values()) resolve(false);
    this.pendingApprovals.clear();
  }

  private async sendReadyState(): Promise<void> {
    const cfg = vscode.workspace.getConfiguration("ezcode");
    const apiKey = cfg.get<string>("provider.apiKey", "");
    const baseUrl = cfg.get<string>("provider.baseUrl", "");
    const model = cfg.get<string>("provider.model", "gpt-4o-mini");
    // 本地服务（Ollama）无需 key，只要有 baseUrl 即视为已配置。
    const configured = apiKey.length > 0 || baseUrl.length > 0;
    this.post({ type: "ready-state", configured, model });
  }

  private post(msg: OutboundMessage): void {
    void this.view?.webview.postMessage(msg);
  }

  /** 生成 webview HTML，带 CSP + nonce。 */
  private renderHtml(webview: vscode.Webview): string {
    const nonce = getNonce();
    const scriptUri = webview.asWebviewUri(
      vscode.Uri.file(
        path.join(this.context.extensionPath, "media", "chat.js")
      )
    );
    const styleUri = webview.asWebviewUri(
      vscode.Uri.file(
        path.join(this.context.extensionPath, "media", "chat.css")
      )
    );

    const csp = [
      `default-src 'none'`,
      `style-src ${webview.cspSource} 'unsafe-inline'`,
      `script-src 'nonce-${nonce}'`,
      `font-src ${webview.cspSource}`,
    ].join("; ");

    return `<!DOCTYPE html>
<html lang="zh-CN">
<head>
  <meta charset="UTF-8" />
  <meta http-equiv="Content-Security-Policy" content="${csp}" />
  <meta name="viewport" content="width=device-width, initial-scale=1.0" />
  <link href="${styleUri}" rel="stylesheet" />
  <title>EZCode</title>
</head>
<body>
  <div id="session-bar">
    <select id="session-select" title="切换会话"></select>
    <button id="new-session-btn" class="icon-btn" title="新建对话" aria-label="新建对话">
      <svg viewBox="0 0 16 16" width="15" height="15" aria-hidden="true"><path fill="currentColor" d="M8 1.5a.75.75 0 0 1 .75.75v5h5a.75.75 0 0 1 0 1.5h-5v5a.75.75 0 0 1-1.5 0v-5h-5a.75.75 0 0 1 0-1.5h5v-5A.75.75 0 0 1 8 1.5Z"/></svg>
    </button>
    <button id="knowledge-btn" class="icon-btn" title="知识库" aria-label="知识库">
      <svg viewBox="0 0 16 16" width="15" height="15" aria-hidden="true"><path fill="currentColor" d="M3 1.75A.75.75 0 0 1 3.75 1h8.5a.75.75 0 0 1 .75.75v12.5a.75.75 0 0 1-1.06.68L8 13.06l-3.94 1.87A.75.75 0 0 1 3 14.25V1.75ZM4.5 2.5v10.06l3.19-1.51a.75.75 0 0 1 .62 0l3.19 1.51V2.5h-7Z"/></svg>
    </button>
    <button id="delete-session-btn" class="icon-btn danger" title="删除当前对话" aria-label="删除当前对话" hidden>
      <svg viewBox="0 0 16 16" width="15" height="15" aria-hidden="true"><path fill="currentColor" d="M6.5 1.75A.75.75 0 0 1 7.25 1h1.5a.75.75 0 0 1 .75.75V3h3.25a.75.75 0 0 1 0 1.5h-.44l-.63 8.16A2 2 0 0 1 10.7 14.5H5.3a2 2 0 0 1-1.98-1.84L2.69 4.5H2.25a.75.75 0 0 1 0-1.5H5.5V1.75ZM4.19 4.5l.62 8.04a.5.5 0 0 0 .5.46h5.38a.5.5 0 0 0 .5-.46l.62-8.04H4.19ZM6.75 6a.75.75 0 0 1 .75.75v4a.75.75 0 0 1-1.5 0v-4A.75.75 0 0 1 6.75 6Zm2.5 0a.75.75 0 0 1 .75.75v4a.75.75 0 0 1-1.5 0v-4A.75.75 0 0 1 9.25 6Z"/></svg>
    </button>
  </div>

  <!-- 知识库管理面板（覆盖在消息区之上，默认隐藏） -->
  <div id="knowledge-panel" hidden>
    <div id="knowledge-head">
      <span class="kp-title">知识库</span>
      <button id="knowledge-close" class="icon-btn" title="关闭" aria-label="关闭">
        <svg viewBox="0 0 16 16" width="14" height="14" aria-hidden="true"><path fill="currentColor" d="M4.28 3.22a.75.75 0 0 0-1.06 1.06L6.94 8l-3.72 3.72a.75.75 0 1 0 1.06 1.06L8 9.06l3.72 3.72a.75.75 0 1 0 1.06-1.06L9.06 8l3.72-3.72a.75.75 0 0 0-1.06-1.06L8 6.94 4.28 3.22Z"/></svg>
      </button>
    </div>
    <div id="knowledge-meta"></div>
    <label id="knowledge-auto" class="kp-toggle">
      <input type="checkbox" id="knowledge-auto-check" checked />
      <span>发送时自动检索知识库并注入相关内容</span>
    </label>
    <div id="knowledge-actions">
      <button id="kp-add">添加文件/文件夹</button>
      <button id="kp-rebuild" class="secondary">重建索引</button>
      <button id="kp-clear" class="secondary danger">清空</button>
    </div>
    <div id="knowledge-docs"></div>
  </div>

  <div id="messages-wrap">
    <div id="messages"></div>
    <button id="jump-latest" title="跳到最新" aria-label="跳到最新" hidden>
      <svg viewBox="0 0 16 16" width="14" height="14" aria-hidden="true"><path fill="currentColor" d="M8 2a.75.75 0 0 1 .75.75v8.19l3.22-3.22a.75.75 0 1 1 1.06 1.06l-4.5 4.5a.75.75 0 0 1-1.06 0l-4.5-4.5a.75.75 0 1 1 1.06-1.06l3.22 3.22V2.75A.75.75 0 0 1 8 2Z"/></svg>
      <span>最新</span>
    </button>
  </div>
  <div id="plan-panel" hidden></div>
  <div id="status-bar"></div>
  <div id="input-area">
    <div id="active-file" hidden></div>
    <div id="context-bar"></div>
    <div id="input-row">
      <button id="at-btn" class="icon-btn" title="引用文件作为上下文" aria-label="引用文件">
        <svg viewBox="0 0 16 16" width="16" height="16" aria-hidden="true"><path fill="currentColor" d="M8 1a7 7 0 0 0 0 14c1.2 0 2.36-.3 3.38-.87a.75.75 0 0 0-.72-1.32A5.5 5.5 0 1 1 13.5 8v.75a1 1 0 0 1-2 0V5.25a.75.75 0 0 0-1.5 0v.28A3 3 0 1 0 8 11a3 3 0 0 0 2.1-.85 2.5 2.5 0 0 0 4.9-.65V8A7 7 0 0 0 8 1Zm0 8.5A1.5 1.5 0 1 1 8 6.5a1.5 1.5 0 0 1 0 3Z"/></svg>
      </button>
      <textarea id="input" rows="1" placeholder="让 EZCode 帮你做点什么…（Enter 发送，Shift+Enter 换行）"></textarea>
      <button id="send-btn" class="icon-btn primary" title="发送" aria-label="发送">
        <svg viewBox="0 0 16 16" width="16" height="16" aria-hidden="true"><path fill="currentColor" d="M1.72 1.72a.75.75 0 0 1 .82-.16l12 5a.75.75 0 0 1 0 1.38l-12 5A.75.75 0 0 1 1.5 12.2L2.9 8 1.5 3.8a.75.75 0 0 1 .22-2.08ZM3.6 8.75l-.86 2.6L11.55 8 2.74 4.65l.86 2.6H8a.75.75 0 0 1 0 1.5H3.6Z"/></svg>
      </button>
      <button id="cancel-btn" class="icon-btn danger" title="停止" aria-label="停止" hidden>
        <svg viewBox="0 0 16 16" width="16" height="16" aria-hidden="true"><path fill="currentColor" d="M5 4.5h6A.5.5 0 0 1 11.5 5v6a.5.5 0 0 1-.5.5H5a.5.5 0 0 1-.5-.5V5a.5.5 0 0 1 .5-.5Z"/></svg>
      </button>
    </div>
  </div>
  <script nonce="${nonce}" src="${scriptUri}"></script>
</body>
</html>`;
  }
}

function getNonce(): string {
  let text = "";
  const possible =
    "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";
  for (let i = 0; i < 32; i++) {
    text += possible.charAt(Math.floor(Math.random() * possible.length));
  }
  return text;
}
