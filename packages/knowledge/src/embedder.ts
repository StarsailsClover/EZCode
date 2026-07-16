/**
 * Embedding 调用层。
 *
 * 走 OpenAI 兼容的 /embeddings 端点（NewAPI、OpenAI 官方、各类中转都支持），
 * 复用用户已配置的 baseUrl + apiKey。用原生 fetch，无 SDK，与 llm 包风格一致。
 *
 * 关键设计：embedding 可能不可用（用户的中转没挂 embedding 渠道）。
 * 这里不吞错——调用失败直接抛出，由上层（KnowledgeBase）决定降级到
 * 本地关键词检索。这样"能用向量就用向量，不能就退关键词"的策略集中在一处。
 */

/** Embedder 配置。 */
export interface EmbedderOptions {
  /** API 基址，如 https://your-newapi.com/v1 。 */
  baseUrl: string;
  /** API Key。 */
  apiKey?: string;
  /** embedding 模型名，默认 text-embedding-3-small。 */
  model?: string;
  /** 单批最多几条文本，默认 64（多数端点上限较宽，保守取值）。 */
  batchSize?: number;
  /** 额外请求头。 */
  headers?: Record<string, string>;
}

const DEFAULT_MODEL = "text-embedding-3-small";
const DEFAULT_BATCH_SIZE = 64;

export class Embedder {
  constructor(private readonly options: EmbedderOptions) {}

  get model(): string {
    return this.options.model ?? DEFAULT_MODEL;
  }

  /**
   * 批量把文本转成向量。返回顺序与输入一致。
   * 任何 HTTP 或解析错误都会抛出，交由上层降级处理。
   */
  async embed(texts: string[], signal?: AbortSignal): Promise<number[][]> {
    if (texts.length === 0) return [];
    const batchSize = this.options.batchSize ?? DEFAULT_BATCH_SIZE;
    const out: number[][] = [];
    for (let i = 0; i < texts.length; i += batchSize) {
      const batch = texts.slice(i, i + batchSize);
      const vectors = await this.embedBatch(batch, signal);
      out.push(...vectors);
    }
    return out;
  }

  /** 单条文本转向量（查询侧常用）。 */
  async embedOne(text: string, signal?: AbortSignal): Promise<number[]> {
    const [v] = await this.embedBatch([text], signal);
    return v;
  }

  private async embedBatch(
    batch: string[],
    signal?: AbortSignal
  ): Promise<number[][]> {
    const url = `${this.options.baseUrl.replace(/\/$/, "")}/embeddings`;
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
      body: JSON.stringify({ model: this.model, input: batch }),
      signal,
    });

    if (!response.ok) {
      const errText = await safeReadText(response);
      throw new Error(
        `Embedding 请求失败：${response.status} ${response.statusText} ${errText}`
      );
    }

    const json = (await response.json()) as {
      data?: Array<{ embedding?: number[]; index?: number }>;
    };
    const data = json.data;
    if (!Array.isArray(data) || data.length !== batch.length) {
      throw new Error(
        `Embedding 响应格式异常：期望 ${batch.length} 条，实得 ${
          Array.isArray(data) ? data.length : "非数组"
        }。`
      );
    }

    // 按 index 排序还原顺序（多数端点已按序返回，稳妥起见显式排序）。
    const sorted = [...data].sort(
      (a, b) => (a.index ?? 0) - (b.index ?? 0)
    );
    return sorted.map((d) => {
      if (!Array.isArray(d.embedding)) {
        throw new Error("Embedding 响应缺少 embedding 数组。");
      }
      return d.embedding;
    });
  }
}

async function safeReadText(response: Response): Promise<string> {
  try {
    return await response.text();
  } catch {
    return "";
  }
}
