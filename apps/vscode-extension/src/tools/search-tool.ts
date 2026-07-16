/**
 * 搜索类工具的落地实现。
 * 基于 Node fs 递归遍历工作区，做文件名 glob 匹配与文本内容检索。
 * 不引入额外依赖；遍历时跳过 node_modules / .git 等重目录。
 *
 * 说明：这里刻意用纯 Node 实现而非 VS Code 的 workspace.findFiles，
 * 是为了让工具逻辑不依赖 vscode 运行时，便于未来在非扩展宿主（如 CLI）复用。
 */

import * as fs from "node:fs/promises";
import * as path from "node:path";
import type { Tool } from "@ezcode/shared";
import type { RiskyTool } from "./file-tools.js";

/** 遍历时始终跳过的目录名。 */
const IGNORED_DIRS = new Set([
  "node_modules",
  ".git",
  "dist",
  "out",
  "bin",
  "obj",
  ".vscode-test",
]);

/** 递归收集工作区内的文件绝对路径（受 limit 上限保护）。 */
async function collectFiles(
  root: string,
  limit: number,
  signal: AbortSignal
): Promise<string[]> {
  const results: string[] = [];

  async function walk(dir: string): Promise<void> {
    if (signal.aborted || results.length >= limit) return;
    let entries;
    try {
      entries = await fs.readdir(dir, { withFileTypes: true });
    } catch {
      return;
    }
    for (const entry of entries) {
      if (signal.aborted || results.length >= limit) return;
      if (entry.isDirectory()) {
        if (IGNORED_DIRS.has(entry.name)) continue;
        await walk(path.join(dir, entry.name));
      } else if (entry.isFile()) {
        results.push(path.join(dir, entry.name));
      }
    }
  }

  await walk(root);
  return results;
}

/** 把简单 glob（* 与 ?）转成正则。仅用于文件名匹配。 */
function globToRegExp(glob: string): RegExp {
  const escaped = glob
    .replace(/[.+^${}()|[\]\\]/g, "\\$&")
    .replace(/\*/g, ".*")
    .replace(/\?/g, ".");
  return new RegExp(`^${escaped}$`, "i");
}

/** 按文件名 glob 查找文件。 */
const findFilesTool: Tool = {
  name: "find_files",
  description:
    "按文件名模式在工作区内查找文件，支持 * 和 ? 通配符（如 *.ts、config.*）。返回相对路径列表。",
  parameters: {
    type: "object",
    properties: {
      pattern: {
        type: "string",
        description: "文件名匹配模式，支持 * 与 ? 通配符",
      },
    },
    required: ["pattern"],
  },
  async execute(args, ctx) {
    const pattern = String(args.pattern ?? "*");
    const regex = globToRegExp(pattern);
    const files = await collectFiles(ctx.workspaceRoot, 5000, ctx.signal);
    const matched = files
      .filter((f) => regex.test(path.basename(f)))
      .map((f) => path.relative(ctx.workspaceRoot, f).replace(/\\/g, "/"))
      .slice(0, 200);
    return {
      content:
        matched.length > 0
          ? matched.join("\n")
          : `未找到匹配 "${pattern}" 的文件。`,
    };
  },
};

/** 在工作区文件内容中检索文本。 */
const grepTool: Tool = {
  name: "search_text",
  description:
    "在工作区所有文本文件中搜索包含指定字符串的行，返回文件路径、行号与该行内容。用于定位代码。",
  parameters: {
    type: "object",
    properties: {
      query: { type: "string", description: "要搜索的文本（大小写不敏感）" },
    },
    required: ["query"],
  },
  async execute(args, ctx) {
    const query = String(args.query ?? "");
    if (query.length === 0) return { content: "搜索内容为空。" };
    const lowerQuery = query.toLowerCase();

    const files = await collectFiles(ctx.workspaceRoot, 5000, ctx.signal);
    const hits: string[] = [];
    const MAX_HITS = 100;

    for (const file of files) {
      if (ctx.signal.aborted || hits.length >= MAX_HITS) break;
      let content: string;
      try {
        content = await fs.readFile(file, "utf-8");
      } catch {
        continue; // 二进制或无法读取的文件跳过。
      }
      // 粗略跳过二进制：含 NUL 字符。
      if (content.includes("\u0000")) continue;

      const rel = path.relative(ctx.workspaceRoot, file).replace(/\\/g, "/");
      const lines = content.split("\n");
      for (let i = 0; i < lines.length; i++) {
        if (lines[i].toLowerCase().includes(lowerQuery)) {
          hits.push(`${rel}:${i + 1}: ${lines[i].trim().slice(0, 200)}`);
          if (hits.length >= MAX_HITS) break;
        }
      }
    }

    return {
      content:
        hits.length > 0
          ? hits.join("\n") +
            (hits.length >= MAX_HITS ? "\n[结果过多，已截断]" : "")
          : `未找到包含 "${query}" 的内容。`,
    };
  },
};

/** 搜索类工具都是只读，标 safe。 */
export const searchTools: RiskyTool[] = [
  { tool: findFilesTool, risk: "safe" },
  { tool: grepTool, risk: "safe" },
];
