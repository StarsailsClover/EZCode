/**
 * 中立契约 <-> OpenAI Chat Completions 格式的双向转换。
 *
 * 我们的 Message 用 content 块数组表达文本 / 工具调用 / 工具结果；
 * OpenAI 则用扁平的 role + content + tool_calls + tool 角色消息。
 * 这一层负责屏蔽差异，让 agent-core 只面向中立契约。
 */

import type {
  Message,
  ToolDefinition,
  TextBlock,
  ToolCallBlock,
  ToolResultBlock,
} from "@ezcode/shared";

/** OpenAI 侧的消息结构（仅覆盖我们用到的字段）。 */
export interface OpenAIMessage {
  role: "system" | "user" | "assistant" | "tool";
  content: string | null;
  tool_calls?: Array<{
    id: string;
    type: "function";
    function: { name: string; arguments: string };
  }>;
  tool_call_id?: string;
}

/** OpenAI 侧的工具定义结构。 */
export interface OpenAITool {
  type: "function";
  function: {
    name: string;
    description: string;
    parameters: Record<string, unknown>;
  };
}

/**
 * 把中立消息数组转成 OpenAI 消息数组。
 * 关键处理：
 * - assistant 消息里的 tool_call 块聚合到 tool_calls 字段；
 * - tool 角色消息里每个 tool_result 块拆成独立的 OpenAI tool 消息
 *   （OpenAI 要求一条 tool 消息对应一个 tool_call_id）。
 */
export function toOpenAIMessages(messages: Message[]): OpenAIMessage[] {
  const out: OpenAIMessage[] = [];

  for (const msg of messages) {
    if (msg.role === "tool") {
      // 每个工具结果块 -> 一条 tool 消息。
      for (const block of msg.content) {
        if (block.type === "tool_result") {
          const r = block as ToolResultBlock;
          out.push({
            role: "tool",
            tool_call_id: r.toolCallId,
            content: r.content,
          });
        }
      }
      continue;
    }

    if (msg.role === "assistant") {
      const text = msg.content
        .filter((b): b is TextBlock => b.type === "text")
        .map((b) => b.text)
        .join("");
      const calls = msg.content.filter(
        (b): b is ToolCallBlock => b.type === "tool_call"
      );

      const oa: OpenAIMessage = {
        role: "assistant",
        content: text.length > 0 ? text : null,
      };
      if (calls.length > 0) {
        oa.tool_calls = calls.map((c) => ({
          id: c.id,
          type: "function",
          function: { name: c.name, arguments: JSON.stringify(c.arguments) },
        }));
      }
      out.push(oa);
      continue;
    }

    // system / user：只取文本块拼接。
    const text = msg.content
      .filter((b): b is TextBlock => b.type === "text")
      .map((b) => b.text)
      .join("");
    out.push({ role: msg.role, content: text });
  }

  return out;
}

/** 把中立工具定义转成 OpenAI tools 数组。 */
export function toOpenAITools(tools: ToolDefinition[]): OpenAITool[] {
  return tools.map((t) => ({
    type: "function",
    function: {
      name: t.name,
      description: t.description,
      parameters: t.parameters,
    },
  }));
}
