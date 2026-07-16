/**
 * @ezcode/shared —— 跨包共享的契约层。
 * agent-core、llm、vscode-extension 都依赖这里定义的类型。
 * 这一层只放类型和纯工具函数，不引入任何运行时重依赖。
 */

export * from "./llm.js";
export * from "./tools.js";
export * from "./events.js";
