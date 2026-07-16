/**
 * 工具注册表：agent 可调用的工具集合。
 * 宿主（VS Code 扩展）在启动时注册具体实现，agent-core 只面向接口。
 */

import type {
  Tool,
  ToolWithRisk,
  ToolRiskLevel,
  ToolDefinition,
} from "@ezcode/shared";

/** 管理一组工具，提供注册、查找、以及导出给模型的定义。 */
export class ToolRegistry {
  private readonly tools = new Map<string, ToolWithRisk>();

  /** 注册一个工具。risk 未标注时默认视为需要确认，偏保守。 */
  register(tool: Tool, risk: ToolRiskLevel = "confirm"): void {
    const withRisk: ToolWithRisk = { ...tool, risk };
    this.tools.set(tool.name, withRisk);
  }

  /** 批量注册。 */
  registerAll(tools: Array<{ tool: Tool; risk: ToolRiskLevel }>): void {
    for (const { tool, risk } of tools) {
      this.register(tool, risk);
    }
  }

  /** 按名查找工具。 */
  get(name: string): ToolWithRisk | undefined {
    return this.tools.get(name);
  }

  /** 是否已注册某工具。 */
  has(name: string): boolean {
    return this.tools.has(name);
  }

  /** 导出所有工具的定义，用于传给模型做 function calling。 */
  definitions(): ToolDefinition[] {
    return [...this.tools.values()].map((t) => ({
      name: t.name,
      description: t.description,
      parameters: t.parameters,
    }));
  }

  /** 当前注册的工具数量。 */
  get size(): number {
    return this.tools.size;
  }
}
