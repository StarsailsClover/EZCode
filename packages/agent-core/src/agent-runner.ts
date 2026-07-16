/**
 * AgentRunner —— Trae 式 agent 循环的核心。
 *
 * 一轮任务的执行模型（借鉴 Trae-agent 的 SWE agent 设计）：
 *   1. 把对话历史 + 工具定义发给模型，流式接收输出；
 *   2. 若模型产生工具调用：逐个执行（写/执行类先过审批门控），把结果回填为 tool 消息；
 *   3. 回到步骤 1，直到模型不再调用工具（自然收尾）或达到 maxSteps；
 *   4. 全程通过 onEvent 向宿主/UI 广播事件，实现实时渲染。
 *
 * 该类不关心具体 LLM 供应商，也不关心工具如何实现——两者都由外部注入，
 * 从而保持 agent 逻辑与运行环境解耦。
 */

import type {
  LLMProvider,
  Message,
  ToolCallBlock,
  ContentBlock,
  CompletionChunk,
  AgentEvent,
  ToolContext,
  PlanStep,
} from "@ezcode/shared";
import type { ToolRegistry } from "./tool-registry.js";
import {
  PLAN_TOOL_NAME,
  planToolDefinition,
  parsePlanSteps,
  renderPlanSummary,
} from "./plan-tool.js";

/** 审批回调：对需要确认的工具调用返回是否放行。 */
export type ApprovalHandler = (call: ToolCallBlock) => Promise<boolean>;

/**
 * 自动放行回调：对需要确认（risk=confirm）的工具调用，返回 true 表示无需人工
 * 审批、直接执行。由宿主根据白名单/整轮开关等策略决定。返回 false 则走正常审批。
 * 保持同步——它只做纯策略判断，不应有副作用。
 */
export type AutoApproveHandler = (call: ToolCallBlock) => boolean;

/** 事件广播回调。 */
export type EventHandler = (event: AgentEvent) => void;

export interface AgentRunnerOptions {
  provider: LLMProvider;
  registry: ToolRegistry;
  model: string;
  /** 系统提示词。 */
  systemPrompt: string;
  /** 单轮任务最大步数（每步 = 一次模型调用），防止死循环。默认 25。 */
  maxSteps?: number;
  /** 工作区根目录，传给工具执行上下文。 */
  workspaceRoot: string;
  /** 需要确认的工具执行前会调用它；不提供则默认放行。 */
  onApproval?: ApprovalHandler;
  /**
   * 对 risk=confirm 的工具，先问它是否可自动放行（命中白名单/整轮开关等）。
   * 返回 true 则跳过人工审批、直接执行，且 tool-call-start 广播时
   * requiresApproval=false（前端卡片直接进入执行态，不闪"待确认"）。
   */
  autoApprove?: AutoApproveHandler;
  /** 事件广播；不提供则丢弃。 */
  onEvent?: EventHandler;
  /**
   * 恢复用的初始历史（不含 system 消息）。
   * 用于从持久化的会话重建 runner，续接之前的对话上下文。
   */
  initialHistory?: Message[];
}

export class AgentRunner {
  private readonly opts: Required<
    Omit<
      AgentRunnerOptions,
      "onApproval" | "onEvent" | "initialHistory" | "autoApprove"
    >
  > &
    Pick<AgentRunnerOptions, "onApproval" | "onEvent" | "autoApprove">;

  /** 对话历史，跨多轮 run 累积。 */
  private readonly history: Message[] = [];

  /** 当前任务计划（Trae 式 todo），由内建 update_plan 工具维护。 */
  private plan: PlanStep[] = [];

  constructor(options: AgentRunnerOptions) {
    const { initialHistory, ...rest } = options;
    this.opts = {
      maxSteps: 25,
      ...rest,
    };
    // system 消息始终置顶且以最新的 systemPrompt 为准。
    this.history.push({
      role: "system",
      content: [{ type: "text", text: options.systemPrompt }],
    });
    // 恢复历史时跳过其中可能夹带的 system 消息，避免重复。
    if (initialHistory && initialHistory.length > 0) {
      for (const msg of initialHistory) {
        if (msg.role !== "system") this.history.push(msg);
      }
    }
  }

  /** 返回当前对话历史的只读快照。 */
  getHistory(): readonly Message[] {
    return this.history;
  }

  /**
   * 执行一轮任务：追加用户输入，跑 agent 循环直到收尾。
   * @param userInput 用户本轮的自然语言输入
   * @param signal 用于取消整轮任务
   */
  async run(userInput: string, signal: AbortSignal): Promise<void> {
    this.history.push({
      role: "user",
      content: [{ type: "text", text: userInput }],
    });
    await this.loop(signal);
  }

  /**
   * 重新生成最后一轮回答：移除最后一条 user 消息之后的全部消息
   * （assistant 回答与中间工具调用都属于可重来的产物），用同一条 user
   * 输入重跑循环。历史中没有 user 消息时静默返回。
   */
  async regenerate(signal: AbortSignal): Promise<void> {
    let lastUser = -1;
    for (let i = this.history.length - 1; i >= 0; i--) {
      if (this.history[i]!.role === "user") {
        lastUser = i;
        break;
      }
    }
    if (lastUser < 0) return;
    this.history.length = lastUser + 1;
    this.resetPlan();
    await this.loop(signal);
  }

  /**
   * 截断历史到第 index 条 user 消息之前（不含它本身），供「编辑并重发」：
   * 调用方随后用新文本调用 run() 续接即可。index 越界返回 false。
   */
  truncateBeforeUser(index: number): boolean {
    let count = 0;
    for (let i = 0; i < this.history.length; i++) {
      if (this.history[i]!.role === "user") {
        if (count === index) {
          this.history.length = i;
          this.resetPlan();
          return true;
        }
        count++;
      }
    }
    return false;
  }

  /** 清空当前计划并通知 UI（重新生成/编辑重发时重置进度）。 */
  private resetPlan(): void {
    if (this.plan.length > 0) {
      this.plan = [];
      this.emit({ type: "plan-updated", steps: [] });
    }
  }

  /** agent 主循环：反复调用模型、执行工具，直到自然收尾或达上限。 */
  private async loop(signal: AbortSignal): Promise<void> {
    this.emit({ type: "status", status: "thinking" });

    try {
      for (let step = 0; step < this.opts.maxSteps; step++) {
        if (signal.aborted) {
          this.emit({ type: "status", status: "cancelled" });
          return;
        }

        const assistantMessage = await this.callModel(signal);
        this.history.push(assistantMessage);
        this.emit({ type: "message-complete", message: assistantMessage });

        const toolCalls = assistantMessage.content.filter(
          (b): b is ToolCallBlock => b.type === "tool_call"
        );

        // 模型不再调用工具 → 任务自然收尾。
        if (toolCalls.length === 0) {
          this.emit({ type: "status", status: "done" });
          return;
        }

        // 执行所有工具调用，把结果回填为一条 tool 消息。
        const resultBlocks: ContentBlock[] = [];
        for (const call of toolCalls) {
          if (signal.aborted) {
            this.emit({ type: "status", status: "cancelled" });
            return;
          }
          const block = await this.executeTool(call, signal);
          resultBlocks.push(block);
        }
        this.history.push({ role: "tool", content: resultBlocks });
        this.emit({ type: "status", status: "thinking" });
      }

      // 达到步数上限仍未收尾。
      this.emit({
        type: "status",
        status: "error",
        detail: `已达最大步数 ${this.opts.maxSteps}，任务未完成。`,
      });
    } catch (err) {
      this.emit({
        type: "status",
        status: "error",
        detail: err instanceof Error ? err.message : String(err),
      });
    }
  }

  /** 调用模型并聚合流式输出为一条完整 assistant 消息。 */
  private async callModel(signal: AbortSignal): Promise<Message> {
    // 工具定义 = 宿主注册的工具 + 内建的 update_plan 规划工具。
    const stream = this.opts.provider.stream({
      model: this.opts.model,
      messages: this.history,
      tools: [...this.opts.registry.definitions(), planToolDefinition],
    });

    let text = "";
    // 按 id 累积工具调用（name + 分片的 arguments JSON 字符串）。
    const toolAcc = new Map<string, { name: string; argsJson: string }>();
    const order: string[] = [];

    for await (const chunk of stream) {
      if (signal.aborted) break;
      this.consumeChunk(chunk, {
        onText: (delta) => {
          text += delta;
          this.emit({ type: "text-delta", delta });
        },
        onReasoning: (delta) => {
          // 思考过程只广播给 UI 展示，不累加进 text（不进对话历史）。
          this.emit({ type: "reasoning-delta", delta });
        },
        onToolStart: (id, name) => {
          if (!toolAcc.has(id)) {
            toolAcc.set(id, { name, argsJson: "" });
            order.push(id);
          }
        },
        onToolDelta: (id, argsDelta) => {
          const acc = toolAcc.get(id);
          if (acc) acc.argsJson += argsDelta;
        },
      });
    }

    const content: ContentBlock[] = [];
    if (text.length > 0) {
      content.push({ type: "text", text });
    }
    for (const id of order) {
      const acc = toolAcc.get(id)!;
      content.push({
        type: "tool_call",
        id,
        name: acc.name,
        arguments: this.parseArgs(acc.argsJson),
      });
    }

    return { role: "assistant", content };
  }

  /** 把一个流式 chunk 分派到对应回调。 */
  private consumeChunk(
    chunk: CompletionChunk,
    handlers: {
      onText: (delta: string) => void;
      onReasoning: (delta: string) => void;
      onToolStart: (id: string, name: string) => void;
      onToolDelta: (id: string, argsDelta: string) => void;
    }
  ): void {
    switch (chunk.type) {
      case "text_delta":
        handlers.onText(chunk.text);
        break;
      case "reasoning_delta":
        handlers.onReasoning(chunk.text);
        break;
      case "tool_call_start":
        handlers.onToolStart(chunk.id, chunk.name);
        break;
      case "tool_call_delta":
        handlers.onToolDelta(chunk.id, chunk.argumentsDelta);
        break;
      case "tool_call_end":
      case "usage":
      case "done":
        // 这些事件当前不改变聚合结果，忽略。
        break;
    }
  }

  /** 宽松解析工具入参 JSON；失败时回退为空对象。 */
  private parseArgs(json: string): Record<string, unknown> {
    const trimmed = json.trim();
    if (trimmed.length === 0) return {};
    try {
      const parsed = JSON.parse(trimmed);
      return typeof parsed === "object" && parsed !== null
        ? (parsed as Record<string, unknown>)
        : {};
    } catch {
      return {};
    }
  }

  /** 执行单个工具调用，含审批门控，返回回填给模型的结果块。 */
  private async executeTool(
    call: ToolCallBlock,
    signal: AbortSignal
  ): Promise<ContentBlock> {
    // 内建规划工具：不经宿主 registry，也不需审批，直接更新计划并广播。
    if (call.name === PLAN_TOOL_NAME) {
      return this.handlePlanUpdate(call);
    }

    const tool = this.opts.registry.get(call.name);

    if (!tool) {
      const content = `未知工具：${call.name}`;
      this.emit({
        type: "tool-call-end",
        callId: call.id,
        content,
        isError: true,
      });
      return {
        type: "tool_result",
        toolCallId: call.id,
        content,
        isError: true,
      };
    }

    // confirm 级工具默认需审批；但若宿主策略（白名单/整轮开关）判定可自动放行，
    // 则视同无需审批：广播时 requiresApproval=false，前端卡片直接进执行态。
    const autoApproved =
      tool.risk === "confirm" && this.opts.autoApprove?.(call) === true;
    const requiresApproval = tool.risk === "confirm" && !autoApproved;
    this.emit({ type: "tool-call-start", call, requiresApproval });

    if (requiresApproval) {
      this.emit({ type: "status", status: "awaiting-approval" });
      const approved = this.opts.onApproval
        ? await this.opts.onApproval(call)
        : true;
      if (!approved) {
        const content = "用户拒绝了该操作。";
        this.emit({
          type: "tool-call-end",
          callId: call.id,
          content,
          isError: true,
        });
        return {
          type: "tool_result",
          toolCallId: call.id,
          content,
          isError: true,
        };
      }
    }

    this.emit({ type: "status", status: "calling-tool" });

    const context: ToolContext = {
      workspaceRoot: this.opts.workspaceRoot,
      signal,
    };

    try {
      const result = await tool.execute(call.arguments, context);
      this.emit({
        type: "tool-call-end",
        callId: call.id,
        content: result.content,
        isError: result.isError ?? false,
      });
      return {
        type: "tool_result",
        toolCallId: call.id,
        content: result.content,
        isError: result.isError,
      };
    } catch (err) {
      const content = `工具执行失败：${
        err instanceof Error ? err.message : String(err)
      }`;
      this.emit({
        type: "tool-call-end",
        callId: call.id,
        content,
        isError: true,
      });
      return {
        type: "tool_result",
        toolCallId: call.id,
        content,
        isError: true,
      };
    }
  }

  /**
   * 处理内建 update_plan 调用：解析完整计划快照，更新状态并广播事件。
   * 回填给模型的是计划的文本摘要，让模型确认当前进度。
   */
  private handlePlanUpdate(call: ToolCallBlock): ContentBlock {
    const requiresApproval = false;
    this.emit({ type: "tool-call-start", call, requiresApproval });

    this.plan = parsePlanSteps(call.arguments);
    this.emit({ type: "plan-updated", steps: this.plan });

    const content = renderPlanSummary(this.plan);
    this.emit({
      type: "tool-call-end",
      callId: call.id,
      content,
      isError: false,
    });
    return {
      type: "tool_result",
      toolCallId: call.id,
      content,
      isError: false,
    };
  }

  /** 返回当前任务计划的只读快照。 */
  getPlan(): readonly PlanStep[] {
    return this.plan;
  }

  private emit(event: AgentEvent): void {
    this.opts.onEvent?.(event);
  }
}
