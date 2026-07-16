/**
 * 中立契约 <-> Anthropic Messages API 格式的转换。
 *
 * Anthropic 与 OpenAI 的主要差异：
 *  - system 不进 messages 数组，而是顶层独立的 system 字段；
 *  - 消息 content 是块数组（text / tool_use / tool_result），天然贴近我们的中立模型；
 *  - 工具结果不是独立的 tool 角色消息，而是 user 消息里的 tool_result 块；
 *  - 工具入参在 tool_use 块里是已解析的对象（input），非字符串。
 */

import type {
  Message,
  ToolDefinition,
  TextBlock,
  ToolCallBlock,
  ToolResultBlock,
} from "@ezcode/shared";

/** Anthropic 侧的 content 块。 */
type AnthropicBlock =
  | { type: "text"; text: string }
  | { type: "tool_use"; id: string; name: string; input: Record<string, unknown> }
  | {
      type: "tool_result";
      tool_use_id: string;
      content: string;
      is_error?: boolean;
    };

/** Anthropic 侧的消息（只有 user / assistant 两种角色）。 */
export interface AnthropicMessage {
  role: "user" | "assistant";
  content: AnthropicBlock[];
}

/** Anthropic 侧工具定义。 */
export interface AnthropicTool {
  name: string;
  description: string;
  input_schema: Record<string, unknown>;
}

/** 转换结果：分离出的 system 文本与消息数组。 */
export interface AnthropicPayload {
  system: string;
  messages: AnthropicMessage[];
}

/**
 * 把中立消息转成 Anthropic 结构。
 * system 消息抽到顶层；tool 角色消息合并为紧邻 assistant 之后的 user 消息里的
 * tool_result 块（Anthropic 要求工具结果由 user 角色回传）。
 */
export function toAnthropicPayload(messages: Message[]): AnthropicPayload {
  let system = "";
  const out: AnthropicMessage[] = [];

  for (const msg of messages) {
    if (msg.role === "system") {
      const text = onlyText(msg);
      system = system.length > 0 ? `${system}\n\n${text}` : text;
      continue;
    }

    if (msg.role === "tool") {
      // 工具结果作为 user 消息的 tool_result 块。
      const blocks: AnthropicBlock[] = [];
      for (const b of msg.content) {
        if (b.type === "tool_result") {
          const r = b as ToolResultBlock;
          blocks.push({
            type: "tool_result",
            tool_use_id: r.toolCallId,
            content: r.content,
            is_error: r.isError,
          });
        }
      }
      if (blocks.length > 0) out.push({ role: "user", content: blocks });
      continue;
    }

    if (msg.role === "assistant") {
      const blocks: AnthropicBlock[] = [];
      for (const b of msg.content) {
        if (b.type === "text") {
          blocks.push({ type: "text", text: (b as TextBlock).text });
        } else if (b.type === "tool_call") {
          const c = b as ToolCallBlock;
          blocks.push({
            type: "tool_use",
            id: c.id,
            name: c.name,
            input: c.arguments,
          });
        }
      }
      out.push({ role: "assistant", content: blocks });
      continue;
    }

    // user
    out.push({
      role: "user",
      content: [{ type: "text", text: onlyText(msg) }],
    });
  }

  return { system, messages: out };
}

/** 中立工具定义 -> Anthropic tools。 */
export function toAnthropicTools(tools: ToolDefinition[]): AnthropicTool[] {
  return tools.map((t) => ({
    name: t.name,
    description: t.description,
    input_schema: t.parameters,
  }));
}

function onlyText(msg: Message): string {
  return msg.content
    .filter((b): b is TextBlock => b.type === "text")
    .map((b) => b.text)
    .join("");
}
