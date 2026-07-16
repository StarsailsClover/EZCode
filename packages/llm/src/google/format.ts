/**
 * 中立契约 <-> Google Gemini generateContent 格式的转换。
 *
 * Gemini 与前两家的主要差异：
 *  - 角色只有 "user" / "model"（assistant 对应 model），system 走顶层
 *    systemInstruction 字段；
 *  - 消息是 contents 数组，每条含 role + parts，part 可以是
 *    { text } / { functionCall } / { functionResponse }；
 *  - 工具调用入参是已解析对象（args），工具结果用 functionResponse 回传；
 *  - 工具定义放在 tools[].functionDeclarations 里。
 */

import type {
  Message,
  ToolDefinition,
  TextBlock,
  ToolCallBlock,
  ToolResultBlock,
} from "@ezcode/shared";

/** Gemini 侧的 part。 */
type GeminiPart =
  | { text: string }
  | { functionCall: { name: string; args: Record<string, unknown> } }
  | {
      functionResponse: {
        name: string;
        response: Record<string, unknown>;
      };
    };

/** Gemini 侧的一条内容。 */
export interface GeminiContent {
  role: "user" | "model";
  parts: GeminiPart[];
}

/** Gemini 工具声明。 */
export interface GeminiTool {
  functionDeclarations: Array<{
    name: string;
    description: string;
    parameters: Record<string, unknown>;
  }>;
}

/** 转换结果：分离出的 systemInstruction 与 contents 数组。 */
export interface GeminiPayload {
  systemInstruction?: { parts: [{ text: string }] };
  contents: GeminiContent[];
}

/**
 * 把中立消息转成 Gemini 结构。
 * system 抽到 systemInstruction；tool 结果映射为 user 角色的 functionResponse part。
 * 工具调用 id 在 Gemini 里不回传，改用工具名关联——因此这里用 name 建映射。
 */
export function toGeminiPayload(messages: Message[]): GeminiPayload {
  let system = "";
  const contents: GeminiContent[] = [];
  // tool_call id -> 工具名，供工具结果回填时按 id 找回 name。
  const callIdToName = new Map<string, string>();

  for (const msg of messages) {
    if (msg.role === "system") {
      const text = onlyText(msg);
      system = system.length > 0 ? `${system}\n\n${text}` : text;
      continue;
    }

    if (msg.role === "tool") {
      const parts: GeminiPart[] = [];
      for (const b of msg.content) {
        if (b.type === "tool_result") {
          const r = b as ToolResultBlock;
          const name = callIdToName.get(r.toolCallId) ?? "unknown_tool";
          parts.push({
            functionResponse: {
              name,
              response: { content: r.content, isError: r.isError ?? false },
            },
          });
        }
      }
      if (parts.length > 0) contents.push({ role: "user", parts });
      continue;
    }

    if (msg.role === "assistant") {
      const parts: GeminiPart[] = [];
      for (const b of msg.content) {
        if (b.type === "text") {
          const t = (b as TextBlock).text;
          if (t.length > 0) parts.push({ text: t });
        } else if (b.type === "tool_call") {
          const c = b as ToolCallBlock;
          callIdToName.set(c.id, c.name);
          parts.push({
            functionCall: { name: c.name, args: c.arguments },
          });
        }
      }
      contents.push({ role: "model", parts });
      continue;
    }

    // user
    contents.push({ role: "user", parts: [{ text: onlyText(msg) }] });
  }

  const payload: GeminiPayload = { contents };
  if (system.length > 0) {
    payload.systemInstruction = { parts: [{ text: system }] };
  }
  return payload;
}

/** 中立工具定义 -> Gemini tools（单个 functionDeclarations 集合）。 */
export function toGeminiTools(tools: ToolDefinition[]): GeminiTool[] {
  if (tools.length === 0) return [];
  return [
    {
      functionDeclarations: tools.map((t) => ({
        name: t.name,
        description: t.description,
        parameters: t.parameters,
      })),
    },
  ];
}

function onlyText(msg: Message): string {
  return msg.content
    .filter((b): b is TextBlock => b.type === "text")
    .map((b) => b.text)
    .join("");
}
