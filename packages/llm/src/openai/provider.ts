/**
 * OpenAI 兼容供应商适配器。
 *
 * 覆盖面：OpenAI 官方、任何兼容 /chat/completions 的中转服务、
 * 以及本地 Ollama / LM Studio（它们都暴露 OpenAI 兼容端点）。
 * 只需配置不同的 baseUrl + apiKey 即可复用同一套逻辑。
 *
 * 实现要点：
 *  - 用 Node 原生 fetch 发起 stream:true 请求；
 *  - 用 parseSSE 逐条解析增量；
 *  - 把 OpenAI 的 delta 结构翻译成中立的 CompletionChunk；
 *  - 工具调用的 arguments 是分片到达的，按 index/id 累积后由上层拼装。
 */

import type {
  LLMProvider,
  ProviderType,
  CompletionRequest,
  CompletionChunk,
  FinishReason,
} from "@ezcode/shared";
import { toOpenAIMessages, toOpenAITools } from "./format.js";
import { parseSSE } from "./sse.js";

export interface OpenAICompatibleOptions {
  /** API 基址，如 https://api.openai.com/v1 或 http://localhost:11434/v1 。 */
  baseUrl: string;
  /** API Key；本地服务（Ollama）可留空。 */
  apiKey?: string;
  /** 额外请求头，用于个别中转服务的鉴权需求。 */
  headers?: Record<string, string>;
}

/** OpenAI 流式 chunk 中一个 tool_call delta 的结构（部分字段）。 */
interface OpenAIToolCallDelta {
  index: number;
  id?: string;
  function?: { name?: string; arguments?: string };
}

export class OpenAICompatibleProvider implements LLMProvider {
  readonly type: ProviderType = "openai-compatible";

  constructor(private readonly options: OpenAICompatibleOptions) {}

  async *stream(
    request: CompletionRequest
  ): AsyncIterable<CompletionChunk> {
    const url = `${this.options.baseUrl.replace(/\/$/, "")}/chat/completions`;

    const body: Record<string, unknown> = {
      model: request.model,
      messages: toOpenAIMessages(request.messages),
      stream: true,
      stream_options: { include_usage: true },
    };
    if (request.tools && request.tools.length > 0) {
      body.tools = toOpenAITools(request.tools);
    }
    if (request.temperature !== undefined) {
      body.temperature = request.temperature;
    }
    if (request.maxTokens !== undefined) {
      body.max_tokens = request.maxTokens;
    }
    if (request.providerOptions) {
      Object.assign(body, request.providerOptions);
    }

    const headers: Record<string, string> = {
      "Content-Type": "application/json",
      ...this.options.headers,
    };
    if (this.options.apiKey) {
      headers.Authorization = `Bearer ${this.options.apiKey}`;
    }

    const response = await fetch(url, {
      method: "POST",
      headers,
      body: JSON.stringify(body),
    });

    if (!response.ok || !response.body) {
      const errText = await safeReadText(response);
      yield { type: "done", finishReason: "error" };
      throw new Error(
        `LLM 请求失败：${response.status} ${response.statusText} ${errText}`
      );
    }

    // 跟踪已 start 过的工具调用 index，避免重复发 start。
    const started = new Set<number>();
    // index → 稳定的调用 id（首帧带 id，后续帧只有 index）。
    const idByIndex = new Map<number, string>();
    let finishReason: FinishReason = "stop";

    for await (const payload of parseSSE(response.body)) {
      let json: any;
      try {
        json = JSON.parse(payload);
      } catch {
        continue;
      }

      // usage 帧（stream_options.include_usage）在最后单独到达，choices 为空。
      if (json.usage && (!json.choices || json.choices.length === 0)) {
        yield {
          type: "usage",
          inputTokens: json.usage.prompt_tokens ?? 0,
          outputTokens: json.usage.completion_tokens ?? 0,
        };
        continue;
      }

      const choice = json.choices?.[0];
      if (!choice) continue;

      const delta = choice.delta ?? {};

      // 推理模型的思考过程：DeepSeek 用 reasoning_content，OpenRouter 等中转
      // 用 reasoning。仅用于 UI 展示，不进对话历史。
      const reasoning = delta.reasoning_content ?? delta.reasoning;
      if (typeof reasoning === "string" && reasoning.length > 0) {
        yield { type: "reasoning_delta", text: reasoning };
      }

      if (typeof delta.content === "string" && delta.content.length > 0) {
        yield { type: "text_delta", text: delta.content };
      }

      if (Array.isArray(delta.tool_calls)) {
        for (const tc of delta.tool_calls as OpenAIToolCallDelta[]) {
          const index = tc.index;
          if (tc.id) idByIndex.set(index, tc.id);
          const id = idByIndex.get(index) ?? `call_${index}`;

          if (!started.has(index)) {
            started.add(index);
            yield {
              type: "tool_call_start",
              id,
              name: tc.function?.name ?? "",
            };
          }
          if (tc.function?.arguments) {
            yield {
              type: "tool_call_delta",
              id,
              argumentsDelta: tc.function.arguments,
            };
          }
        }
      }

      if (choice.finish_reason) {
        finishReason = mapFinishReason(choice.finish_reason);
        // 对已 start 的工具调用补发 end。
        for (const index of started) {
          const id = idByIndex.get(index) ?? `call_${index}`;
          yield { type: "tool_call_end", id };
        }
      }
    }

    yield { type: "done", finishReason };
  }
}

function mapFinishReason(raw: string): FinishReason {
  switch (raw) {
    case "stop":
      return "stop";
    case "length":
      return "length";
    case "tool_calls":
    case "function_call":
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
