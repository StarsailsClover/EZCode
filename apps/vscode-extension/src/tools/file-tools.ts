/**
 * 文件类工具的落地实现。
 * agent-core 只定义 Tool 契约，真正的文件读写在这里，基于 Node fs + VS Code API。
 *
 * 安全约束（呼应安全护栏）：
 *  - 所有路径都限制在工作区根目录内，拒绝越界访问（防目录穿越）；
 *  - 读类工具标 safe（自动放行），写类工具标 confirm（需用户确认）。
 */

import * as fs from "node:fs/promises";
import * as path from "node:path";
import type { Tool, ToolRiskLevel } from "@ezcode/shared";

/** 把工具与其风险级别打包，便于批量注册。 */
export interface RiskyTool {
  tool: Tool;
  risk: ToolRiskLevel;
}

/** 解析并校验路径，确保落在工作区内。越界则抛错。 */
function resolveInWorkspace(workspaceRoot: string, relativePath: string): string {
  const abs = path.resolve(workspaceRoot, relativePath);
  const normalizedRoot = path.resolve(workspaceRoot);
  if (abs !== normalizedRoot && !abs.startsWith(normalizedRoot + path.sep)) {
    throw new Error(`路径越界，拒绝访问：${relativePath}`);
  }
  return abs;
}

/** 读取文件内容。 */
const readFileTool: Tool = {
  name: "read_file",
  description:
    "读取工作区内指定文件的完整文本内容。path 为相对于工作区根目录的路径。",
  parameters: {
    type: "object",
    properties: {
      path: { type: "string", description: "相对工作区根目录的文件路径" },
    },
    required: ["path"],
  },
  async execute(args, ctx) {
    const rel = String(args.path ?? "");
    const abs = resolveInWorkspace(ctx.workspaceRoot, rel);
    const content = await fs.readFile(abs, "utf-8");
    // 超长文件截断，避免撑爆上下文。
    const MAX = 60_000;
    if (content.length > MAX) {
      return {
        content: `${content.slice(0, MAX)}\n\n[内容过长，已截断，共 ${content.length} 字符]`,
      };
    }
    return { content };
  },
};

/** 写入（覆盖或新建）文件。 */
const writeFileTool: Tool = {
  name: "write_file",
  description:
    "把内容写入工作区内指定文件（覆盖已有内容，不存在则创建，必要时自动建目录）。path 为相对路径。",
  parameters: {
    type: "object",
    properties: {
      path: { type: "string", description: "相对工作区根目录的文件路径" },
      content: { type: "string", description: "要写入的完整文本内容" },
    },
    required: ["path", "content"],
  },
  async execute(args, ctx) {
    const rel = String(args.path ?? "");
    const content = String(args.content ?? "");
    const abs = resolveInWorkspace(ctx.workspaceRoot, rel);
    await fs.mkdir(path.dirname(abs), { recursive: true });
    await fs.writeFile(abs, content, "utf-8");
    return { content: `已写入 ${rel}（${content.length} 字符）。` };
  },
};

/** 列出目录内容。 */
const listDirTool: Tool = {
  name: "list_dir",
  description:
    "列出工作区内某目录下的文件与子目录。path 为相对路径，留空表示工作区根目录。",
  parameters: {
    type: "object",
    properties: {
      path: {
        type: "string",
        description: "相对工作区根目录的目录路径，留空为根目录",
      },
    },
  },
  async execute(args, ctx) {
    const rel = String(args.path ?? "");
    const abs = resolveInWorkspace(ctx.workspaceRoot, rel || ".");
    const entries = await fs.readdir(abs, { withFileTypes: true });
    const lines = entries
      .filter((e) => e.name !== "node_modules" && !e.name.startsWith(".git"))
      .map((e) => (e.isDirectory() ? `${e.name}/` : e.name))
      .sort();
    return { content: lines.length > 0 ? lines.join("\n") : "（空目录）" };
  },
};

/** 导出所有文件类工具及其风险级别。 */
export const fileTools: RiskyTool[] = [
  { tool: readFileTool, risk: "safe" },
  { tool: writeFileTool, risk: "confirm" },
  { tool: listDirTool, risk: "safe" },
];
