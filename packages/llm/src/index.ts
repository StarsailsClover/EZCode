/**
 * @ezcode/llm —— 多供应商 LLM 管理层。
 * 借鉴 Cherry Studio 的多供应商模型，但只保留适配逻辑，UI 归 IDE 层。
 *
 * 已实现三家原生适配器 + 一个兼容适配器，对上层暴露统一的 LLMProvider 契约：
 *  - OpenAI 兼容（覆盖 OpenAI 官方 / 中转 / 本地 Ollama、LM Studio）；
 *  - Anthropic（Claude Messages API）；
 *  - Google（Gemini generateContent）。
 */

export * from "./openai/provider.js";
export * from "./anthropic/provider.js";
export * from "./google/provider.js";
export { createProvider } from "./factory.js";
