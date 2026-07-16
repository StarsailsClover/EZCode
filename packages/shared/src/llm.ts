/**
 * LLM 抽象层的公共契约。
 * 设计目标：用一套中立的消息/请求/流式事件模型，屏蔽各家供应商
 * （OpenAI / Anthropic / Google / 兼容 OpenAI 的第三方）的差异。
 * 这一思路借鉴 Cherry Studio 的多供应商模型，但只保留类型契约。
 */

/** 一条对话消息的角色。 */
export type MessageRole = "system" | "user" | "assistant" | "tool";

/** 文本内容块。 */
export interface TextBlock {
  type: "text";
  text: string;
}

/** 模型发起的一次工具调用。 */
export interface ToolCallBlock {
  type: "tool_call";
  /** 供应商返回的调用 id，用于把结果配对回去。 */
  id: string;
  /** 工具名，对应 ToolDefinition.name。 */
  name: string;
  /** 已解析的入参对象（由适配层从字符串 JSON 解析）。 */
  arguments: Record<string, unknown>;
}

/** 工具执行结果，回填给模型。 */
export interface ToolResultBlock {
  type: "tool_result";
  /** 对应的 ToolCallBlock.id。 */
  toolCallId: string;
  /** 结果文本（成功输出或错误说明）。 */
  content: string;
  /** 是否为错误结果，便于模型区分。 */
  isError?: boolean;
}

export type ContentBlock = TextBlock | ToolCallBlock | ToolResultBlock;

/** 一条完整消息，内容由若干块组成。 */
export interface Message {
  role: MessageRole;
  content: ContentBlock[];
}

/** 单个工具的定义，传给模型用于 function calling。 */
export interface ToolDefinition {
  name: string;
  description: string;
  /** JSON Schema 描述入参结构。 */
  parameters: Record<string, unknown>;
}

/** 一次补全请求的中立参数。 */
export interface CompletionRequest {
  model: string;
  messages: Message[];
  tools?: ToolDefinition[];
  temperature?: number;
  maxTokens?: number;
  /** 透传给供应商的额外参数，用于覆盖默认行为。 */
  providerOptions?: Record<string, unknown>;
}

/** 流式补全过程中产生的增量事件。 */
export type CompletionChunk =
  | { type: "text_delta"; text: string }
  | { type: "reasoning_delta"; text: string }
  | { type: "tool_call_start"; id: string; name: string }
  | { type: "tool_call_delta"; id: string; argumentsDelta: string }
  | { type: "tool_call_end"; id: string }
  | { type: "usage"; inputTokens: number; outputTokens: number }
  | { type: "done"; finishReason: FinishReason };

/** 模型停止生成的原因。 */
export type FinishReason = "stop" | "length" | "tool_calls" | "error";

/** 支持的供应商类型。 */
export type ProviderType = "openai" | "anthropic" | "google" | "openai-compatible";

/** 单个供应商的配置。 */
export interface ProviderConfig {
  id: string;
  type: ProviderType;
  /** 展示名，如 "OpenAI"、"本地 Ollama"。 */
  name: string;
  apiKey?: string;
  /** 自定义 base URL，用于兼容 OpenAI 的第三方或本地服务。 */
  baseUrl?: string;
  /** 该供应商下可用的模型 id 列表。 */
  models: string[];
}

/**
 * LLM 供应商适配器接口。每家供应商实现一个。
 * 只暴露流式接口，非流式在上层用聚合实现。
 */
export interface LLMProvider {
  readonly type: ProviderType;
  /** 以流式方式产生补全增量。 */
  stream(request: CompletionRequest): AsyncIterable<CompletionChunk>;
}
