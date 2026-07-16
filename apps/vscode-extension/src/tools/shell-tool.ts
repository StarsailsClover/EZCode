/**
 * 终端命令执行工具。
 * 属于高风险操作，标 confirm，执行前需用户批准。
 *
 * 实现用 child_process.spawn 在工作区根目录执行，捕获 stdout/stderr，
 * 并受 AbortSignal 与超时双重约束，避免命令挂死拖垮 agent 循环。
 */

import { spawn } from "node:child_process";
import type { Tool } from "@ezcode/shared";
import type { RiskyTool } from "./file-tools.js";

/** 命令执行的最长时限（毫秒）。 */
const DEFAULT_TIMEOUT_MS = 120_000;

/** 输出捕获上限，防止刷屏撑爆上下文。 */
const MAX_OUTPUT = 30_000;

const runCommandTool: Tool = {
  name: "run_command",
  description:
    "在工作区根目录执行一条 shell 命令并返回输出。用于构建、测试、安装依赖、跑脚本等。属于高风险操作，会请求用户确认。",
  parameters: {
    type: "object",
    properties: {
      command: { type: "string", description: "要执行的完整命令行" },
    },
    required: ["command"],
  },
  execute(args, ctx) {
    const command = String(args.command ?? "").trim();
    if (command.length === 0) {
      return Promise.resolve({ content: "命令为空。", isError: true });
    }

    return new Promise((resolve) => {
      // 用系统 shell 执行，兼容管道/重定向等；Windows 用 cmd，其余用 /bin/sh。
      const isWindows = process.platform === "win32";
      const shell = isWindows ? "cmd.exe" : "/bin/sh";
      const shellArgs = isWindows ? ["/c", command] : ["-c", command];

      const child = spawn(shell, shellArgs, {
        cwd: ctx.workspaceRoot,
        env: process.env,
      });

      let stdout = "";
      let stderr = "";
      let settled = false;

      const timer = setTimeout(() => {
        if (!settled) {
          child.kill();
          finish(`命令超时（>${DEFAULT_TIMEOUT_MS}ms），已终止。\n${combine()}`, true);
        }
      }, DEFAULT_TIMEOUT_MS);

      const onAbort = () => {
        if (!settled) {
          child.kill();
          finish("命令被取消。", true);
        }
      };
      ctx.signal.addEventListener("abort", onAbort, { once: true });

      function combine(): string {
        const out = [stdout, stderr].filter((s) => s.length > 0).join("\n---stderr---\n");
        return out.length > MAX_OUTPUT
          ? `${out.slice(0, MAX_OUTPUT)}\n[输出过长，已截断]`
          : out;
      }

      function finish(content: string, isError: boolean) {
        if (settled) return;
        settled = true;
        clearTimeout(timer);
        ctx.signal.removeEventListener("abort", onAbort);
        resolve({ content: content || "（无输出）", isError });
      }

      child.stdout.on("data", (d: Buffer) => {
        stdout += d.toString();
      });
      child.stderr.on("data", (d: Buffer) => {
        stderr += d.toString();
      });
      child.on("error", (err) => {
        finish(`无法启动命令：${err.message}`, true);
      });
      child.on("close", (code) => {
        const output = combine();
        finish(
          `退出码：${code ?? "unknown"}\n${output}`,
          code !== 0
        );
      });
    });
  },
};

export const shellTools: RiskyTool[] = [
  { tool: runCommandTool, risk: "confirm" },
];
