# EZCode

AI 原生的 Agent IDE —— 在 VS Code 中让智能体读写代码、执行命令、完成多步编码任务。

## 功能

- **自绘聊天面板**：侧边栏活动栏 EZCode 图标打开，流式对话、Markdown 渲染、代码块一键复制。
- **Agent 能动手**：内建文件读写、shell 执行、代码搜索、知识库检索四类工具。写/执行类操作需你审批放行，读类自动执行。
- **写文件 diff 预览**：审批前弹出 VS Code 原生 diff（左=磁盘现状，右=智能体提议），改什么一目了然。
- **多步规划**：复杂任务智能体先列 todo 计划再逐条执行，面板实时显示进度。
- **上下文引用**：`@文件` 或右键「把选区加入对话」，把代码带进对话。
- **多会话**：按工作区隔离，历史持久化，随时切换/新建。
- **检查点回滚**：基于影子 git 对每回合整树快照，一键把工作区还原到某回合开始前（含智能体造成的所有改动）。
- **知识库（RAG）**：本地 embedding 向量检索，中转不支持时自动降级为关键词检索。
- **多供应商**：OpenAI 兼容（含中转/Ollama/LM Studio）、Anthropic、Google Gemini 原生直连。
- **折叠推理**：DeepSeek-R1、o1、Claude 扩展思考、Gemini thinking 的思考过程可折叠展示。

## 配置

在 VS Code 设置中搜索 `EZCode`：

- `ezcode.provider.type`：供应商类型（`openai` / `openai-compatible` / `anthropic` / `google`）
- `ezcode.provider.baseUrl`：API 基址
- `ezcode.provider.apiKey`：API Key（本地服务可留空）
- `ezcode.provider.model`：模型 id
- `ezcode.agent.maxSteps`：单轮任务最大步数（默认 25）
- `ezcode.knowledge.embeddingModel`：知识库 embedding 模型（默认 `text-embedding-3-small`）

## 安装

从 GitHub Releases 下载 `.vsix`，在 VS Code 中通过「扩展 → … → 从 VSIX 安装」加载。

## 许可

AGPL-3.0-only
