/**
 * 内建的多步规划工具 update_plan（Trae 式 todo 分解）。
 *
 * 与其它工具不同，它不由宿主注册、也不落地到文件系统，而是由 AgentRunner
 * 内部拦截执行：解析出计划步骤，更新 runner 的计划状态，并广播
 * plan-updated 事件供 UI 渲染。因此这里只导出「定义 + 解析逻辑」，
 * 真正的状态维护在 AgentRunner 里。
 *
 * 设计取舍：模型每次调用都提交「完整」计划快照（而非增量补丁），
 * UI 直接用最新快照重绘，避免增量合并的边界问题。
 */

import type { PlanStep, PlanStepStatus, ToolDefinition } from "@ezcode/shared";

/** 内建规划工具的名字。 */
export const PLAN_TOOL_NAME = "update_plan";

/** 提供给模型的 update_plan 工具定义（function calling schema）。 */
export const planToolDefinition: ToolDefinition = {
  name: PLAN_TOOL_NAME,
  description:
    "维护当前任务的执行计划（todo 列表）。面对需要多步完成的任务时，先用它列出计划，" +
    "然后每完成一步就再次调用以更新状态。每次都要提交完整的步骤列表（含已完成项），" +
    "而不是只发变化的部分。简单的一步任务无需使用。",
  parameters: {
    type: "object",
    properties: {
      steps: {
        type: "array",
        description: "完整的计划步骤列表，按执行顺序排列。",
        items: {
          type: "object",
          properties: {
            text: {
              type: "string",
              description: "该步骤要做的事，简明扼要。",
            },
            status: {
              type: "string",
              enum: ["pending", "in_progress", "done"],
              description:
                "步骤状态：pending 未开始 / in_progress 进行中 / done 已完成。",
            },
          },
          required: ["text", "status"],
        },
      },
    },
    required: ["steps"],
  },
};

/** 校验并规范化一个状态字符串，非法值回退为 pending。 */
function normalizeStatus(raw: unknown): PlanStepStatus {
  return raw === "in_progress" || raw === "done"
    ? raw
    : "pending";
}

/**
 * 把 update_plan 的入参解析成规范化的计划步骤列表。
 * 宽松处理：忽略缺 text 的项，状态非法则回退 pending，id 按顺序重排。
 */
export function parsePlanSteps(args: Record<string, unknown>): PlanStep[] {
  const rawSteps = Array.isArray(args.steps) ? args.steps : [];
  const steps: PlanStep[] = [];
  for (const item of rawSteps) {
    if (typeof item !== "object" || item === null) continue;
    const rec = item as Record<string, unknown>;
    const text = typeof rec.text === "string" ? rec.text.trim() : "";
    if (text.length === 0) continue;
    steps.push({
      id: steps.length + 1,
      text,
      status: normalizeStatus(rec.status),
    });
  }
  return steps;
}

/** 生成回填给模型的计划文本摘要，让模型确认当前进度。 */
export function renderPlanSummary(steps: PlanStep[]): string {
  if (steps.length === 0) return "计划已清空。";
  const mark: Record<PlanStepStatus, string> = {
    pending: "[ ]",
    in_progress: "[~]",
    done: "[x]",
  };
  const lines = steps.map((s) => `${mark[s.status]} ${s.id}. ${s.text}`);
  return `计划已更新：\n${lines.join("\n")}`;
}
