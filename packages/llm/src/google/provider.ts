/**
 * Google Gemini 原生适配器。
 *
 * 用 streamGenerateContent?alt=sse 走 SSE 流式（每个 data 是一个
 * GenerateContentResponse 片段）。与前两家的差异：
 *  - 鉴权用 URL 上的 ?key= 或 x-goog-api-key 头；
 *  - 每个片段的 candidates[0].content.parts 里混合 text 与 functionCall；
 *  - functionCall 一次性给全（args 已是对象），不像 OpenAI/Anthropic 分片，
 *    因此这里在收到时直接产出 start + 完整 delta + end 三连事件，交由上层聚合。
 */

import type {
  LLMProvider,
  ProviderType,
  CompletionRequest,
  CompletionChunk,
  FinishReason,
} from "@ezcode/shared";
import { toGeminiPayload, toGeminiTools } from "./format.js";
import { parseSSE } from "../openai/sse.js";

export interface GeminiOptions {
  /** API 基址，默认 https://generativelanguage.googleapis.com 。 */
  baseUrl?: string;
  apiKey: string;
  /** API 版本段，默认 v1beta（函数调用需要 v1beta）。 */
  apiVersion?: string;
  headers?: Record<string, string>;
}

const DEFAULT_BASE_URL = "https://generativelanguage.googleapis.com";
const DEFAULT_API_VERSION = "v1beta";

export class GeminiProvider implements LLMProvider {
  readonly type: ProviderType = "google";

  constructor(private readonly options: GeminiOptions) {}

  async *stream(request: CompletionRequest): AsyncIterable<CompletionChunk> {
    const base = (this.options.baseUrl ?? DEFAULT_BASE_URL).replace(/\/$/, "");
    const version = this.options.apiVersion ?? DEFAULT_API_VERSION;
    const url =
      `${base}/${version}/models/${request.model}:streamGenerateContent?alt=sse`;

    const { systemInstruction, contents } = toGeminiPayload(request.messages);

    const body: Record<string, unknown> = { contents };
    if (systemInstruction) body.systemInstruction = systemInstruction;
    if (request.tools && request.tools.length > 0) {
      body.tools = toGeminiTools(request.tools);
    }
    const genConfig: Record<string, unknown> = {};
    if (request.temperature !== undefined) {
      genConfig.temperature = request.temperature;
    }
    if (request.maxTokens !== undefined) {
      genConfig.maxOutputTokens = request.maxTokens;
    }
    if (Object.keys(genConfig).length > 0) body.generationConfig = genConfig;
    if (request.providerOptions) Object.assign(body, request.providerOptions);

    const headers: Record<string, string> = {
      "Content-Type": "application/json",
      "x-goog-api-key": this.options.apiKey,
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
        `Gemini 请求失败：${response.status} ${response.statusText} ${errText}`
      );
    }

    // 为 functionCall 生成稳定 id（Gemini 不提供调用 id）。
    let callSeq = 0;
    let finishReason: FinishReason = "stop";

    for await (const payload of parseSSE(response.body)) {
      let evt: Record<string, any>;
      try {
        evt = JSON.parse(payload);
      } catch {
        continue;
      }

      const candidate = evt.candidates?.[0];
      if (!candidate) continue;

      const parts = candidate.content?.parts;
      if (Array.isArray(parts)) {
        for (const part of parts) {
          if (typeof part.text === "string" && part.text.length > 0) {
            // thought:true 标记该 part 是思考过程（thinking），仅 UI 展示。
            if (part.thought === true) {
              yield { type: "reasoning_delta", text: part.text };
            } else {
              yield { type: "text_delta", text: part.text };
            }
          } else if (part.functionCall) {
            // Gemini 一次性给出完整调用：拆成 start + delta + end 三连，
            // 让上层的通用聚合逻辑无需特殊处理。
            const id = `gemini_call_${callSeq++}`;
            const fc = part.functionCall;
            yield { type: "tool_call_start", id, name: fc.name ?? "" };
            yield {
              type: "tool_call_delta",
              id,
              argumentsDelta: JSON.stringify(fc.args ?? {}),
            };
            yield { type: "tool_call_end", id };
          }
        }
      }

      if (candidate.finishReason) {
        finishReason = mapFinishReason(candidate.finishReason);
      }
      if (evt.usageMetadata) {
        yield {
          type: "usage",
          inputTokens: evt.usageMetadata.promptTokenCount ?? 0,
          outputTokens: evt.usageMetadata.candidatesTokenCount ?? 0,
        };
      }
    }

    yield { type: "done", finishReason };
  }
}

function mapFinishReason(raw: string): FinishReason {
  switch (raw) {
    case "STOP":
      return "stop";
    case "MAX_TOKENS":
      return "length";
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
