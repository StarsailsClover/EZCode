/**
 * KnowledgeBase —— 知识库门面。
 *
 * 把 chunker + embedder + store 串成一条 RAG 链路，并集中处理
 * 「向量优先、embedding 不可用则退关键词」的降级策略：
 *  - 索引时：切块 → 尝试 embedding；成功则连向量一起存，失败则只存文本
 *    （检索时自动走 BM25），且不阻断索引流程。
 *  - 检索时：尝试对查询做 embedding；成功且库内有向量则语义检索，
 *    否则 BM25。
 *
 * 这样用户无需预先确认自己的中转支不支持 embedding——支持就享受语义检索，
 * 不支持也能用关键词检索，且随时挂上 embedding 渠道即自动升级。
 */

import { chunkDocument, type Chunk, type ChunkOptions } from "./chunker.js";
import { Embedder, type EmbedderOptions } from "./embedder.js";
import {
  VectorStore,
  type SearchHit,
  type SearchMode,
} from "./store.js";

/** 索引一个文档的入参。 */
export interface IndexDocInput {
  /** 文档标识（相对工作区路径）。 */
  docId: string;
  /** 文档全文。 */
  content: string;
}

/** 索引结果汇总。 */
export interface IndexResult {
  /** 成功索引的文档数。 */
  docCount: number;
  /** 产生的 chunk 总数。 */
  chunkCount: number;
  /** 是否用上了 embedding（false = 已降级到关键词）。 */
  embedded: boolean;
  /** 降级原因（embedded 为 false 且非"未配置"时给出）。 */
  degradeReason?: string;
}

/** 检索结果。 */
export interface KnowledgeSearchResult {
  hits: SearchHit[];
  mode: SearchMode;
}

export interface KnowledgeBaseOptions {
  /** 持久化 JSON 的绝对路径。 */
  storePath: string;
  /** embedding 配置；不提供则纯关键词模式。 */
  embedder?: EmbedderOptions;
  /** 切块参数。 */
  chunk?: ChunkOptions;
}

export class KnowledgeBase {
  private readonly store: VectorStore;
  private readonly embedder?: Embedder;
  private readonly chunkOptions?: ChunkOptions;

  constructor(options: KnowledgeBaseOptions) {
    this.store = new VectorStore(options.storePath);
    this.embedder = options.embedder
      ? new Embedder(options.embedder)
      : undefined;
    this.chunkOptions = options.chunk;
  }

  /** 加载已有索引。幂等。 */
  async load(): Promise<void> {
    await this.store.load();
  }

  /** 已索引文档数。 */
  get docCount(): number {
    return this.store.listDocs().length;
  }

  /** 已索引 chunk 数。 */
  get chunkCount(): number {
    return this.store.size;
  }

  /** 已索引文档列表。 */
  listDocs(): string[] {
    return this.store.listDocs();
  }

  /**
   * 当前库的检索模式：库内有向量记录则 "vector"，否则 "keyword"。
   * 供 UI 显示当前走的是语义还是关键词检索。
   */
  get retrievalMode(): SearchMode {
    return this.store.hasVectors ? "vector" : "keyword";
  }

  /** 生成向量所用的 embedding 模型名（无则 undefined）。 */
  get embeddingModelName(): string | undefined {
    return this.store.modelName;
  }

  /**
   * 索引一批文档（覆盖同 docId 的旧内容），随后落盘。
   * embedding 失败时自动降级为仅文本存储，不抛错。
   */
  async indexDocuments(
    docs: IndexDocInput[],
    signal?: AbortSignal
  ): Promise<IndexResult> {
    await this.store.load();

    // 1. 切块。
    const allChunks: Chunk[] = [];
    for (const doc of docs) {
      const chunks = chunkDocument(doc.docId, doc.content, this.chunkOptions);
      allChunks.push(...chunks);
    }

    if (allChunks.length === 0) {
      return { docCount: 0, chunkCount: 0, embedded: false };
    }

    // 2. 尝试 embedding。
    let vectors: number[][] | undefined;
    let embedded = false;
    let degradeReason: string | undefined;

    if (this.embedder) {
      try {
        vectors = await this.embedder.embed(
          allChunks.map((c) => c.text),
          signal
        );
        embedded = true;
        this.store.setEmbeddingModel(this.embedder.model);
      } catch (err) {
        // 降级：不带向量存储，检索时走 BM25。
        vectors = undefined;
        embedded = false;
        degradeReason = err instanceof Error ? err.message : String(err);
      }
    }

    // 3. 写入 + 落盘。按 docId 分组覆盖。
    // 先移除这批 docId 的旧记录，再整体写入（upsertChunks 已含覆盖语义）。
    this.store.upsertChunks(allChunks, vectors);
    await this.store.save();

    return {
      docCount: new Set(docs.map((d) => d.docId)).size,
      chunkCount: allChunks.length,
      embedded,
      degradeReason,
    };
  }

  /**
   * 检索。尝试对查询做 embedding，成功且库内有向量则语义检索，否则 BM25。
   */
  async search(
    query: string,
    topK = 5,
    signal?: AbortSignal
  ): Promise<KnowledgeSearchResult> {
    await this.store.load();

    let queryVector: number[] | undefined;
    if (this.embedder) {
      try {
        queryVector = await this.embedder.embedOne(query, signal);
      } catch {
        // 查询 embedding 失败 → 退 BM25。
        queryVector = undefined;
      }
    }

    const { hits, mode } = this.store.search(query, queryVector, topK);
    return { hits, mode };
  }

  /** 删除某文档的索引并落盘。返回删除的 chunk 数。 */
  async removeDoc(docId: string): Promise<number> {
    await this.store.load();
    const removed = this.store.removeDoc(docId);
    if (removed > 0) await this.store.save();
    return removed;
  }

  /** 清空整库并落盘。 */
  async clear(): Promise<void> {
    await this.store.load();
    this.store.clear();
    await this.store.save();
  }
}
