/**
 * Agent 运行过程中向宿主/UI 广播的事件流。
 * agent-core 是事件的生产者；VS Code 扩展的 webview 消费这些事件做实时渲染。
 * 设计成可序列化的 discriminated union，便于跨 postMessage 边界传输。
 */

import type { Message, ToolCallBlock } from "./llm.js";

/** 一轮 agent 任务的生命周期状态。 */
export type AgentRunStatus =
  | "idle"
  | "thinking"
  | "calling-tool"
  | "awaiting-approval"
  | "done"
  | "error"
  | "cancelled";

/** 模型流式输出的文本增量。 */
export interface TextDeltaEvent {
  type: "text-delta";
  /** 本次追加的文本片段。 */
  delta: string;
}

/**
 * 模型流式输出的「思考过程」增量（DeepSeek-R1 / o1 等推理模型的 reasoning_content）。
 * 仅用于 UI 展示（可折叠区），不进对话历史、不回传给模型——多数推理 API
 * 明确要求 reasoning_content 不得作为上文重新提交，否则报错。
 */
export interface ReasoningDeltaEvent {
  type: "reasoning-delta";
  /** 本次追加的思考文本片段。 */
  delta: string;
}

/** 模型完成一条完整的 assistant 消息（含可能的工具调用）。 */
export interface MessageCompleteEvent {
  type: "message-complete";
  message: Message;
}

/** agent 决定调用某个工具，等待（或已获得）批准。 */
export interface ToolCallStartEvent {
  type: "tool-call-start";
  call: ToolCallBlock;
  /** 该工具是否需要用户确认。 */
  requiresApproval: boolean;
}

/** 工具执行结束，回填结果。 */
export interface ToolCallEndEvent {
  type: "tool-call-end";
  callId: string;
  content: string;
  isError: boolean;
}

/** 整轮任务状态变化。 */
export interface StatusEvent {
  type: "status";
  status: AgentRunStatus;
  /** 出错或取消时的说明。 */
  detail?: string;
}

/** 计划中单个步骤的状态。 */
export type PlanStepStatus = "pending" | "in_progress" | "done";

/** 计划中的一个步骤（Trae 式 todo 分解的一项）。 */
export interface PlanStep {
  /** 步骤序号（从 1 开始），供 UI 稳定标识。 */
  id: number;
  /** 步骤描述。 */
  text: string;
  /** 步骤状态。 */
  status: PlanStepStatus;
}

/**
 * agent 更新了任务计划（todo 列表）。
 * agent 通过 update_plan 工具维护计划，每次变更都广播完整快照，
 * UI 直接用最新快照重绘，无需增量合并。
 */
export interface PlanUpdatedEvent {
  type: "plan-updated";
  steps: PlanStep[];
}

/** agent 事件联合类型。 */
export type AgentEvent =
  | TextDeltaEvent
  | ReasoningDeltaEvent
  | MessageCompleteEvent
  | ToolCallStartEvent
  | ToolCallEndEvent
  | StatusEvent
  | PlanUpdatedEvent;
