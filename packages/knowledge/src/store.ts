/**
 * 向量存储 + 检索。
 *
 * 存储：一个知识库 = 若干「记录」，每条记录 = chunk 元信息 + 可选向量。
 * 持久化为单个 JSON 文件（.ezcode/knowledge/<name>.json），MVP 阶段够用。
 * 坚决不引原生向量库（sqlite-vss/hnswlib）——那是 Electron 打包噩梦，
 * 等 chunk 规模真的上万再平滑升级。
 *
 * 检索：双模式，由记录是否带向量自动决定。
 *  - 向量模式：查询向量与各记录向量算余弦相似度，取 top-k（语义检索）。
 *  - 关键词模式：BM25 打分（embedding 不可用时的兜底，纯本地字面匹配）。
 * 同一个库内可能混有带向量/不带向量的记录（比如中途 embedding 挂了），
 * search 时优先用向量记录；查询向量缺失则整体退到 BM25。
 */

import * as fs from "node:fs/promises";
import * as path from "node:path";
import type { Chunk } from "./chunker.js";

/** 存储中的一条记录。 */
export interface KnowledgeRecord {
  id: string;
  docId: string;
  text: string;
  startLine: number;
  endLine: number;
  /** 该 chunk 的向量；embedding 不可用时为 undefined。 */
  vector?: number[];
}

/** 检索命中项。 */
export interface SearchHit {
  record: KnowledgeRecord;
  /** 相似度/相关性得分，越大越相关。 */
  score: number;
}

/** 磁盘上的持久化结构。 */
interface StoreFile {
  version: 1;
  /** 生成向量所用的 embedding 模型名，供检索时校验一致性。 */
  embeddingModel?: string;
  records: KnowledgeRecord[];
}

/** 检索模式标识，供上层提示用户当前走的是语义还是关键词。 */
export type SearchMode = "vector" | "keyword";

export class VectorStore {
  private records: KnowledgeRecord[] = [];
  private embeddingModel?: string;
  private loaded = false;

  /**
   * @param filePath 持久化 JSON 的绝对路径。
   */
  constructor(private readonly filePath: string) {}

  /** 从磁盘加载（若文件不存在则视为空库）。幂等。 */
  async load(): Promise<void> {
    if (this.loaded) return;
    try {
      const raw = await fs.readFile(this.filePath, "utf-8");
      const parsed = JSON.parse(raw) as StoreFile;
      this.records = Array.isArray(parsed.records) ? parsed.records : [];
      this.embeddingModel = parsed.embeddingModel;
    } catch {
      // 文件不存在或损坏 → 空库起步。
      this.records = [];
      this.embeddingModel = undefined;
    }
    this.loaded = true;
  }

  /** 落盘。 */
  async save(): Promise<void> {
    await fs.mkdir(path.dirname(this.filePath), { recursive: true });
    const data: StoreFile = {
      version: 1,
      embeddingModel: this.embeddingModel,
      records: this.records,
    };
    await fs.writeFile(this.filePath, JSON.stringify(data), "utf-8");
  }

  /** 当前记录数。 */
  get size(): number {
    return this.records.length;
  }

  /** 已索引的文档 id 列表（去重）。 */
  listDocs(): string[] {
    return [...new Set(this.records.map((r) => r.docId))];
  }

  /** 库内是否存在带向量的记录（判定当前是语义还是关键词模式）。 */
  get hasVectors(): boolean {
    return this.records.some((r) => r.vector && r.vector.length > 0);
  }

  /** 记录本库向量所用的 embedding 模型名。 */
  setEmbeddingModel(model: string | undefined): void {
    this.embeddingModel = model;
  }

  get modelName(): string | undefined {
    return this.embeddingModel;
  }

  /**
   * 追加一批 chunk（可带向量）。同一 docId 的旧记录会先被清除，
   * 实现「重新索引一个文件」的覆盖语义。
   */
  upsertChunks(chunks: Chunk[], vectors?: number[][]): void {
    const docIds = new Set(chunks.map((c) => c.docId));
    this.records = this.records.filter((r) => !docIds.has(r.docId));
    chunks.forEach((c, i) => {
      this.records.push({
        id: c.id,
        docId: c.docId,
        text: c.text,
        startLine: c.startLine,
        endLine: c.endLine,
        vector: vectors ? vectors[i] : undefined,
      });
    });
  }

  /** 移除某文档的全部记录。返回删除条数。 */
  removeDoc(docId: string): number {
    const before = this.records.length;
    this.records = this.records.filter((r) => r.docId !== docId);
    return before - this.records.length;
  }

  /** 清空整库。 */
  clear(): void {
    this.records = [];
  }

  /**
   * 检索 top-k。
   * @param queryVector 查询向量；提供且库内有向量记录 → 走语义检索，否则退 BM25。
   * @param queryText 查询原文；BM25 兜底与 queryVector 缺失时使用。
   */
  search(
    queryText: string,
    queryVector: number[] | undefined,
    topK = 5
  ): { hits: SearchHit[]; mode: SearchMode } {
    const hasVectors = this.records.some((r) => r.vector && r.vector.length > 0);
    if (queryVector && hasVectors) {
      return { hits: this.searchByVector(queryVector, topK), mode: "vector" };
    }
    return { hits: this.searchByKeyword(queryText, topK), mode: "keyword" };
  }

  /** 余弦相似度检索。 */
  private searchByVector(queryVector: number[], topK: number): SearchHit[] {
    const qNorm = norm(queryVector);
    if (qNorm === 0) return [];
    const scored: SearchHit[] = [];
    for (const r of this.records) {
      if (!r.vector || r.vector.length !== queryVector.length) continue;
      const score = dot(queryVector, r.vector) / (qNorm * norm(r.vector) || 1);
      scored.push({ record: r, score });
    }
    scored.sort((a, b) => b.score - a.score);
    return scored.slice(0, topK);
  }

  /** BM25 关键词检索（纯本地兜底）。 */
  private searchByKeyword(queryText: string, topK: number): SearchHit[] {
    const queryTerms = tokenize(queryText);
    if (queryTerms.length === 0) return [];

    const docs = this.records.map((r) => tokenize(r.text));
    const avgLen =
      docs.reduce((s, d) => s + d.length, 0) / (docs.length || 1);

    // 计算每个查询词的文档频率（df）。
    const df = new Map<string, number>();
    for (const term of new Set(queryTerms)) {
      let count = 0;
      for (const d of docs) if (d.includes(term)) count++;
      df.set(term, count);
    }

    const N = docs.length;
    const k1 = 1.5;
    const b = 0.75;
    const scored: SearchHit[] = [];

    docs.forEach((d, i) => {
      const tf = new Map<string, number>();
      for (const t of d) tf.set(t, (tf.get(t) ?? 0) + 1);
      let score = 0;
      for (const term of queryTerms) {
        const f = tf.get(term);
        if (!f) continue;
        const n = df.get(term) ?? 0;
        const idf = Math.log(1 + (N - n + 0.5) / (n + 0.5));
        const denom = f + k1 * (1 - b + (b * d.length) / avgLen);
        score += idf * ((f * (k1 + 1)) / denom);
      }
      if (score > 0) scored.push({ record: this.records[i], score });
    });

    scored.sort((a, b) => b.score - a.score);
    return scored.slice(0, topK);
  }
}

// ---- 数学 / 分词辅助 ----

function dot(a: number[], b: number[]): number {
  let s = 0;
  for (let i = 0; i < a.length; i++) s += a[i] * b[i];
  return s;
}

function norm(v: number[]): number {
  let s = 0;
  for (const x of v) s += x * x;
  return Math.sqrt(s);
}

/**
 * 极简分词：小写化，按非字母数字（含 CJK 保留）切分。
 * 对中文按单字切（BM25 兜底够用，不追求精细分词）。
 */
function tokenize(text: string): string[] {
  const lowered = text.toLowerCase();
  const tokens: string[] = [];
  // 连续的英文/数字算一个词；CJK 字符逐字成词。
  const re = /[a-z0-9]+|[\u4e00-\u9fff]/g;
  let m: RegExpExecArray | null;
  while ((m = re.exec(lowered)) !== null) {
    tokens.push(m[0]);
  }
  return tokens;
}
