/**
 * Agent 工具的执行契约。
 * agent-core 定义工具循环，具体工具（读文件/写文件/跑终端/搜代码）
 * 由宿主（VS Code 扩展）注入实现，从而与运行环境解耦。
 */

/** 工具执行时可访问的上下文（由宿主提供）。 */
export interface ToolContext {
  /** 当前工作区根目录的绝对路径。 */
  workspaceRoot: string;
  /** 用于取消长时间运行工具的信号。 */
  signal: AbortSignal;
}

/** 工具执行结果。 */
export interface ToolExecutionResult {
  /** 回填给模型的文本内容。 */
  content: string;
  /** 是否为错误。 */
  isError?: boolean;
}

/**
 * 一个可执行工具：定义 + 实现。
 * definition 用于告知模型；execute 由宿主真正落地。
 */
export interface Tool {
  name: string;
  description: string;
  /** JSON Schema 描述入参。 */
  parameters: Record<string, unknown>;
  /** 执行工具。入参已按 schema 解析为对象。 */
  execute(
    args: Record<string, unknown>,
    context: ToolContext
  ): Promise<ToolExecutionResult>;
}

/**
 * 需要用户批准的工具类别。
 * 借鉴安全护栏：读类操作自动放行，写/执行类需确认。
 */
export type ToolRiskLevel = "safe" | "confirm";

/** 为工具附加风险标注，供 UI 决定是否弹确认。 */
export interface ToolWithRisk extends Tool {
  risk: ToolRiskLevel;
}
