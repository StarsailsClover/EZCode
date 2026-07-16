/**
 * 知识库检索工具 search_knowledge。
 *
 * 与其它工具不同，它依赖扩展侧的 KnowledgeManager 实例，因此用工厂函数
 * 注入。检索为只读操作，标 safe（自动放行）。
 *
 * 返回给模型的是命中片段的文本 + 出处（文件路径 + 行号），让 agent 能
 * 引用来源、必要时再 read_file 看全文。
 */

import type { Tool } from "@ezcode/shared";
import type { RiskyTool } from "./file-tools.js";
import type { KnowledgeManager } from "../knowledge-manager.js";

/** 用 KnowledgeManager 构造 search_knowledge 工具。 */
export function createKnowledgeTools(
  manager: KnowledgeManager
): RiskyTool[] {
  const searchTool: Tool = {
    name: "search_knowledge",
    description:
      "在项目知识库中检索与查询最相关的内容片段。当你需要了解项目的设计、" +
      "约定、文档或某个概念时优先用它——它能做语义检索，比逐个 read_file 更高效。" +
      "返回若干片段及其出处（文件路径与行号）。",
    parameters: {
      type: "object",
      properties: {
        query: {
          type: "string",
          description: "检索查询，用自然语言描述你想找的内容。",
        },
        topK: {
          type: "number",
          description: "返回的片段数，默认 5。",
        },
      },
      required: ["query"],
    },
    async execute(args, ctx) {
      const query = String(args.query ?? "").trim();
      if (query.length === 0) {
        return { content: "查询为空。", isError: true };
      }
      const topK =
        typeof args.topK === "number" && args.topK > 0
          ? Math.min(Math.floor(args.topK), 20)
          : 5;

      const result = await manager.search(query, topK, ctx.signal);
      if (!result) {
        return {
          content: "知识库不可用（未打开工作区）。",
          isError: true,
        };
      }
      if (result.hits.length === 0) {
        return {
          content:
            "知识库中没有找到相关内容。可能知识库为空，或该主题尚未被索引。",
        };
      }

      const modeLabel = result.mode === "vector" ? "语义检索" : "关键词检索";
      const blocks = result.hits.map((hit, i) => {
        const r = hit.record;
        return `【片段 ${i + 1}】来源：${r.docId} 第 ${r.startLine}-${r.endLine} 行（相关性 ${hit.score.toFixed(3)}）\n${r.text}`;
      });
      return {
        content: `（${modeLabel}，共 ${result.hits.length} 条）\n\n${blocks.join("\n\n---\n\n")}`,
      };
    },
  };

  return [{ tool: searchTool, risk: "safe" }];
}
