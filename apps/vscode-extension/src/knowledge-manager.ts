/**
 * 知识库管理器（扩展侧）。
 *
 * 把 @ezcode/knowledge 的 KnowledgeBase 接入 VS Code：
 *  - 从配置读 embedder 参数（复用 provider 的 baseUrl/apiKey + knowledge 的 embeddingModel）；
 *  - 索引文件/文件夹：遍历目录、跳过二进制与常见忽略项、读文本后交给 KnowledgeBase；
 *  - 供 search_knowledge 工具检索；
 *  - 配置变更时作废重建（同 runner 的策略）。
 *
 * 存储落在工作区的 .ezcode/knowledge/default.json，按工作区天然隔离。
 */

import * as vscode from "vscode";
import * as path from "node:path";
import {
  KnowledgeBase,
  type EmbedderOptions,
  type KnowledgeSearchResult,
  type SearchMode,
} from "@ezcode/knowledge";

/** 知识库概况，供 webview 管理面板渲染。 */
export interface KnowledgeStats {
  /** 是否可用（false = 未打开工作区）。 */
  available: boolean;
  /** 已索引的文档相对路径列表。 */
  docs: string[];
  /** 片段总数。 */
  chunkCount: number;
  /** 当前检索模式：向量（语义）或关键词。 */
  mode: SearchMode;
  /** 生成向量所用的 embedding 模型名（关键词模式下为 undefined）。 */
  model?: string;
}

/** 遍历目录时跳过的目录名。 */
const SKIP_DIRS = new Set([
  "node_modules",
  ".git",
  "dist",
  "out",
  "bin",
  "obj",
  ".ezcode",
  ".vscode",
]);

/** 只索引这些扩展名的文本文件（其余视为二进制/无意义）。 */
const TEXT_EXTENSIONS = new Set([
  ".ts", ".tsx", ".js", ".jsx", ".mjs", ".cjs",
  ".json", ".jsonc", ".yaml", ".yml", ".toml", ".ini",
  ".md", ".markdown", ".txt", ".rst",
  ".py", ".java", ".c", ".h", ".cpp", ".hpp", ".cs", ".go", ".rs",
  ".rb", ".php", ".swift", ".kt", ".scala", ".sh", ".bash", ".ps1",
  ".html", ".htm", ".css", ".scss", ".less", ".vue", ".svelte",
  ".sql", ".graphql", ".proto", ".xml",
]);

/** 单文件最大索引字节数，超过则跳过（避免超大生成文件）。 */
const MAX_FILE_BYTES = 1_000_000;

export class KnowledgeManager {
  private kb?: KnowledgeBase;
  private workspaceRoot?: string;

  /** 知识库内容变更（索引/删除/清空）时触发，供 UI 刷新管理面板。 */
  private readonly onDidChangeEmitter = new vscode.EventEmitter<void>();
  readonly onDidChange = this.onDidChangeEmitter.event;

  constructor(private readonly context: vscode.ExtensionContext) {
    context.subscriptions.push(this.onDidChangeEmitter);
    // 知识库配置变更（embedding 模型、provider 的 base/key）时作废重建。
    vscode.workspace.onDidChangeConfiguration(
      (e) => {
        if (
          e.affectsConfiguration("ezcode.provider") ||
          e.affectsConfiguration("ezcode.knowledge")
        ) {
          this.kb = undefined;
          // 模型/渠道变了，检索模式可能随之改变，通知 UI 刷新。
          this.onDidChangeEmitter.fire();
        }
      },
      undefined,
      context.subscriptions
    );
  }

  /** 主动通知内容变更（索引/删除/清空后调用）。 */
  private fireChanged(): void {
    this.onDidChangeEmitter.fire();
  }

  /** 惰性构建 KnowledgeBase（首次索引/检索时）。无工作区返回 undefined。 */
  private ensureKb(): KnowledgeBase | undefined {
    if (this.kb) return this.kb;

    const root = vscode.workspace.workspaceFolders?.[0]?.uri.fsPath;
    if (!root) {
      void vscode.window.showWarningMessage(
        "EZCode 知识库需要先打开一个文件夹作为工作区。"
      );
      return undefined;
    }
    this.workspaceRoot = root;

    const cfg = vscode.workspace.getConfiguration("ezcode");
    const baseUrl = cfg.get<string>(
      "provider.baseUrl",
      "https://api.openai.com/v1"
    );
    const apiKey = cfg.get<string>("provider.apiKey", "");
    const embeddingModel = cfg.get<string>(
      "knowledge.embeddingModel",
      "text-embedding-3-small"
    );

    // 只要有 baseUrl 就尝试 embedding；失败时 KnowledgeBase 会自动降级到关键词。
    const embedder: EmbedderOptions | undefined = baseUrl
      ? {
          baseUrl,
          apiKey: apiKey || undefined,
          model: embeddingModel,
        }
      : undefined;

    const storePath = path.join(
      root,
      ".ezcode",
      "knowledge",
      "default.json"
    );

    this.kb = new KnowledgeBase({ storePath, embedder });
    return this.kb;
  }

  /** 已索引的概况文本，供 UI/命令展示。 */
  async summary(): Promise<string> {
    const kb = this.ensureKb();
    if (!kb) return "（未打开工作区）";
    await kb.load();
    if (kb.chunkCount === 0) return "知识库为空。用「添加到知识库」索引文件或文件夹。";
    return `已索引 ${kb.docCount} 个文档、${kb.chunkCount} 个片段。`;
  }

  /**
   * 知识库结构化概况，供 webview 管理面板渲染。
   * available=false 表示未打开工作区（面板显示占位提示）。
   */
  async stats(): Promise<KnowledgeStats> {
    const kb = this.ensureKb();
    if (!kb) {
      return { available: false, docs: [], chunkCount: 0, mode: "keyword" };
    }
    await kb.load();
    return {
      available: true,
      docs: kb.listDocs(),
      chunkCount: kb.chunkCount,
      mode: kb.retrievalMode,
      model: kb.embeddingModelName,
    };
  }

  /** 删除单个已索引文档。返回删除的片段数。 */
  async removeDoc(docId: string): Promise<number> {
    const kb = this.ensureKb();
    if (!kb) return 0;
    const removed = await kb.removeDoc(docId);
    if (removed > 0) this.fireChanged();
    return removed;
  }

  /**
   * 索引一批 URI（文件或文件夹）。返回一句人类可读的结果。
   * 通过 progress 回调可选地报告进度。
   */
  async indexUris(
    uris: vscode.Uri[],
    signal?: AbortSignal
  ): Promise<string> {
    const kb = this.ensureKb();
    if (!kb || !this.workspaceRoot) return "未打开工作区，无法索引。";

    // 1. 收集所有待索引文件。
    const files: vscode.Uri[] = [];
    for (const uri of uris) {
      await this.collectFiles(uri, files);
    }
    if (files.length === 0) {
      return "没有可索引的文本文件（可能都是二进制或被忽略的类型）。";
    }

    // 2. 读内容 + 组装为 IndexDocInput。
    const docs: { docId: string; content: string }[] = [];
    for (const file of files) {
      try {
        const stat = await vscode.workspace.fs.stat(file);
        if (stat.size > MAX_FILE_BYTES) continue;
        const bytes = await vscode.workspace.fs.readFile(file);
        const content = Buffer.from(bytes).toString("utf-8");
        // 简单二进制检测：含 NUL 字符则跳过。
        if (content.includes("\u0000")) continue;
        const docId = path
          .relative(this.workspaceRoot, file.fsPath)
          .replace(/\\/g, "/");
        docs.push({ docId, content });
      } catch {
        // 单文件读失败不影响整体。
        continue;
      }
    }

    if (docs.length === 0) {
      return "选中的文件都无法读取为文本。";
    }

    // 3. 交给 KnowledgeBase 索引（内部处理 embedding + 降级）。
    const result = await kb.indexDocuments(docs, signal);
    this.fireChanged();

    const mode = result.embedded ? "语义（向量）" : "关键词（BM25）";
    let msg = `已索引 ${result.docCount} 个文档、${result.chunkCount} 个片段，检索模式：${mode}。`;
    if (!result.embedded && result.degradeReason) {
      msg += `\n（embedding 不可用，已降级到关键词检索。原因：${result.degradeReason}）`;
    }
    return msg;
  }

  /** 检索知识库，返回结构化结果供工具使用。 */
  async search(
    query: string,
    topK = 5,
    signal?: AbortSignal
  ): Promise<KnowledgeSearchResult | undefined> {
    const kb = this.ensureKb();
    if (!kb) return undefined;
    await kb.load();
    if (kb.chunkCount === 0) return { hits: [], mode: "keyword" };
    return kb.search(query, topK, signal);
  }

  /** 清空知识库。 */
  async clear(): Promise<void> {
    const kb = this.ensureKb();
    if (!kb) return;
    await kb.clear();
    this.fireChanged();
  }

  /** 已索引的文档列表。 */
  async listDocs(): Promise<string[]> {
    const kb = this.ensureKb();
    if (!kb) return [];
    await kb.load();
    return kb.listDocs();
  }

  /**
   * 递归收集一个 URI 下的可索引文本文件。
   * 目录则遍历（跳过 SKIP_DIRS），文件则按扩展名过滤。
   */
  private async collectFiles(
    uri: vscode.Uri,
    out: vscode.Uri[]
  ): Promise<void> {
    let stat: vscode.FileStat;
    try {
      stat = await vscode.workspace.fs.stat(uri);
    } catch {
      return;
    }

    if (stat.type === vscode.FileType.File) {
      const ext = path.extname(uri.fsPath).toLowerCase();
      if (TEXT_EXTENSIONS.has(ext)) out.push(uri);
      return;
    }

    if (stat.type === vscode.FileType.Directory) {
      const base = path.basename(uri.fsPath);
      if (SKIP_DIRS.has(base)) return;
      let entries: [string, vscode.FileType][];
      try {
        entries = await vscode.workspace.fs.readDirectory(uri);
      } catch {
        return;
      }
      for (const [name, type] of entries) {
        const child = vscode.Uri.joinPath(uri, name);
        if (type === vscode.FileType.Directory && SKIP_DIRS.has(name)) continue;
        await this.collectFiles(child, out);
      }
    }
  }
}
