/**
 * @ezcode/knowledge —— 知识库（RAG）核心。
 *
 * 借鉴 Cherry Studio 的知识库能力，但只保留检索内核，UI 归 IDE 层。
 * 一条 RAG 链路：切块（chunker）→ 向量化（embedder）→ 存储与检索（store），
 * 由 KnowledgeBase 门面统一编排，并内置「向量优先、失败退关键词」的降级策略。
 *
 * 不依赖任何原生向量库：向量存本地 JSON，暴力余弦扫描，MVP 阶段足够；
 * embedding 走 OpenAI 兼容 /embeddings 端点，复用用户已有的中转配置。
 */

export { chunkDocument } from "./chunker.js";
export type { Chunk, ChunkOptions } from "./chunker.js";
export { Embedder } from "./embedder.js";
export type { EmbedderOptions } from "./embedder.js";
export { VectorStore } from "./store.js";
export type {
  KnowledgeRecord,
  SearchHit,
  SearchMode,
} from "./store.js";
export { KnowledgeBase } from "./knowledge-base.js";
export type {
  KnowledgeBaseOptions,
  IndexDocInput,
  IndexResult,
  KnowledgeSearchResult,
} from "./knowledge-base.js";
