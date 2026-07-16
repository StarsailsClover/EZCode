/**
 * Anthropic（Claude）原生适配器。
 *
 * 用 Messages API（/v1/messages，stream:true）。与 OpenAI 的差异在流式事件上：
 *  - 事件类型丰富：message_start / content_block_start / content_block_delta /
 *    content_block_stop / message_delta / message_stop；
 *  - 文本增量在 content_block_delta.delta.text；
 *  - 工具调用：content_block_start 带 tool_use（含 id/name），
 *    入参分片在后续 content_block_delta.delta.partial_json；
 *  - 用 content block 的 index 关联同一个块。
 *
 * 复用通用 parseSSE 逐条取 data 负载。Anthropic 的 SSE 每个事件有 event: 行
 * 和 data: 行，我们只需 data（其中的 type 字段已足够区分）。
 */

import type {
  LLMProvider,
  ProviderType,
  CompletionRequest,
  CompletionChunk,
  FinishReason,
} from "@ezcode/shared";
import { toAnthropicPayload, toAnthropicTools } from "./format.js";
import { parseSSE } from "../openai/sse.js";

export interface AnthropicOptions {
  /** API 基址，默认 https://api.anthropic.com 。 */
  baseUrl?: string;
  apiKey: string;
  /** anthropic-version 头，默认 2023-06-01。 */
  version?: string;
  /** 额外请求头。 */
  headers?: Record<string, string>;
}

const DEFAULT_BASE_URL = "https://api.anthropic.com";
const DEFAULT_VERSION = "2023-06-01";
/** Anthropic 必填 max_tokens，用户未指定时的兜底值。 */
const DEFAULT_MAX_TOKENS = 4096;

export class AnthropicProvider implements LLMProvider {
  readonly type: ProviderType = "anthropic";

  constructor(private readonly options: AnthropicOptions) {}

  async *stream(request: CompletionRequest): AsyncIterable<CompletionChunk> {
    const base = (this.options.baseUrl ?? DEFAULT_BASE_URL).replace(/\/$/, "");
    const url = `${base}/v1/messages`;

    const { system, messages } = toAnthropicPayload(request.messages);

    const body: Record<string, unknown> = {
      model: request.model,
      messages,
      stream: true,
      max_tokens: request.maxTokens ?? DEFAULT_MAX_TOKENS,
    };
    if (system.length > 0) body.system = system;
    if (request.tools && request.tools.length > 0) {
      body.tools = toAnthropicTools(request.tools);
    }
    if (request.temperature !== undefined) {
      body.temperature = request.temperature;
    }
    if (request.providerOptions) Object.assign(body, request.providerOptions);

    const headers: Record<string, string> = {
      "Content-Type": "application/json",
      "x-api-key": this.options.apiKey,
      "anthropic-version": this.options.version ?? DEFAULT_VERSION,
      ...this.options.headers,
    };

    const response = await fetch(url, {
      method: "POST",
      headers,
      body: JSON.stringify(body),
    });

    if (!response.ok || !response.body) {
      const errText = await safeReadText(response);
      yield { type: "done", finishReason: "error" };
      throw new Error(
        `Anthropic 请求失败：${response.status} ${response.statusText} ${errText}`
      );
    }

    // content block index -> 是否为 tool_use，及其调用 id。
    const toolBlocks = new Map<number, { id: string }>();
    let finishReason: FinishReason = "stop";

    for await (const payload of parseSSE(response.body)) {
      let evt: any;
      try {
        evt = JSON.parse(payload);
      } catch {
        continue;
      }

      switch (evt.type) {
        case "content_block_start": {
          const block = evt.content_block;
          if (block?.type === "tool_use") {
            toolBlocks.set(evt.index, { id: block.id });
            yield {
              type: "tool_call_start",
              id: block.id,
              name: block.name ?? "",
            };
          }
          break;
        }
        case "content_block_delta": {
          const delta = evt.delta;
          if (delta?.type === "text_delta" && delta.text) {
            yield { type: "text_delta", text: delta.text };
          } else if (delta?.type === "thinking_delta" && delta.thinking) {
            // 扩展思考（extended thinking）：仅 UI 展示，不进对话历史。
            yield { type: "reasoning_delta", text: delta.thinking };
          } else if (delta?.type === "input_json_delta") {
            const tb = toolBlocks.get(evt.index);
            if (tb && typeof delta.partial_json === "string") {
              yield {
                type: "tool_call_delta",
                id: tb.id,
                argumentsDelta: delta.partial_json,
              };
            }
          }
          break;
        }
        case "content_block_stop": {
          const tb = toolBlocks.get(evt.index);
          if (tb) yield { type: "tool_call_end", id: tb.id };
          break;
        }
        case "message_delta": {
          if (evt.delta?.stop_reason) {
            finishReason = mapStopReason(evt.delta.stop_reason);
          }
          if (evt.usage) {
            yield {
              type: "usage",
              inputTokens: evt.usage.input_tokens ?? 0,
              outputTokens: evt.usage.output_tokens ?? 0,
            };
          }
          break;
        }
        case "message_stop":
          // 收尾在循环结束后统一 yield done。
          break;
        case "error":
          yield { type: "done", finishReason: "error" };
          throw new Error(
            `Anthropic 流式错误：${evt.error?.message ?? "unknown"}`
          );
      }
    }

    yield { type: "done", finishReason };
  }
}

function mapStopReason(raw: string): FinishReason {
  switch (raw) {
    case "end_turn":
    case "stop_sequence":
      return "stop";
    case "max_tokens":
      return "length";
    case "tool_use":
      return "tool_calls";
    default:
      return "stop";
  }
}

async function safeReadText(response: Response): Promise<string> {
  try {
    return await response.text();
  } catch {
    return "";
  }
}
