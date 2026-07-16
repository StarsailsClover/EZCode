/**
 * 供应商工厂：按 ProviderConfig 创建对应的 LLMProvider 实例。
 * 上层（IDE 扩展）只管理配置，不关心具体适配器类型。
 *
 * 现已为四类供应商提供原生适配：
 *  - openai / openai-compatible：OpenAI 兼容适配器（官方 / 中转 / 本地 Ollama、LM Studio）；
 *  - anthropic：Claude Messages API 原生适配器；
 *  - google：Gemini generateContent 原生适配器。
 */

import type { LLMProvider, ProviderConfig } from "@ezcode/shared";
import { OpenAICompatibleProvider } from "./openai/provider.js";
import { AnthropicProvider } from "./anthropic/provider.js";
import { GeminiProvider } from "./google/provider.js";

/** OpenAI 官方默认基址，配置未显式给出 baseUrl 时使用。 */
const OPENAI_DEFAULT_BASE_URL = "https://api.openai.com/v1";

/** 根据配置创建供应商实例。 */
export function createProvider(config: ProviderConfig): LLMProvider {
  switch (config.type) {
    case "openai":
      return new OpenAICompatibleProvider({
        baseUrl: config.baseUrl ?? OPENAI_DEFAULT_BASE_URL,
        apiKey: config.apiKey,
      });
    case "openai-compatible":
      // baseUrl 对兼容/第三方供应商是必填，缺失时抛出明确错误。
      if (!config.baseUrl) {
        throw new Error(
          `供应商 "${config.name}"（${config.type}）缺少 baseUrl，无法创建。`
        );
      }
      return new OpenAICompatibleProvider({
        baseUrl: config.baseUrl,
        apiKey: config.apiKey,
      });
    case "anthropic":
      if (!config.apiKey) {
        throw new Error(`供应商 "${config.name}"（anthropic）缺少 apiKey。`);
      }
      return new AnthropicProvider({
        apiKey: config.apiKey,
        // 允许自定义 baseUrl（如自建代理），否则用官方默认。
        baseUrl: config.baseUrl,
      });
    case "google":
      if (!config.apiKey) {
        throw new Error(`供应商 "${config.name}"（google）缺少 apiKey。`);
      }
      return new GeminiProvider({
        apiKey: config.apiKey,
        baseUrl: config.baseUrl,
      });
    default: {
      const exhaustive: never = config.type;
      throw new Error(`不支持的供应商类型：${String(exhaustive)}`);
    }
  }
}
