/**
 * EZCode VS Code 扩展入口。
 * 注册聊天侧栏与命令，把 agent 核心接入 IDE。
 */

import * as vscode from "vscode";
import { ChatPanelProvider } from "./chat-panel.js";
import { KnowledgeManager } from "./knowledge-manager.js";

export function activate(context: vscode.ExtensionContext): void {
  const knowledge = new KnowledgeManager(context);
  const chatProvider = new ChatPanelProvider(context, knowledge);

  context.subscriptions.push(
    vscode.window.registerWebviewViewProvider(
      ChatPanelProvider.viewId,
      chatProvider,
      { webviewOptions: { retainContextWhenHidden: true } }
    )
  );

  context.subscriptions.push(
    vscode.commands.registerCommand("ezcode.newChat", () => {
      chatProvider.startNewChat();
    }),
    vscode.commands.registerCommand("ezcode.openSettings", () => {
      void vscode.commands.executeCommand(
        "workbench.action.openSettings",
        "ezcode"
      );
    }),
    vscode.commands.registerCommand("ezcode.addSelectionToChat", () => {
      chatProvider.addSelectionToChat();
    }),
    // 知识库：添加文件/文件夹到索引。可从资源管理器右键（带 uri）触发，
    // 也可从命令面板（无 uri，回退到当前文件）触发。
    vscode.commands.registerCommand(
      "ezcode.addToKnowledge",
      async (uri?: vscode.Uri, selected?: vscode.Uri[]) => {
        const uris =
          selected && selected.length > 0
            ? selected
            : uri
              ? [uri]
              : vscode.window.activeTextEditor
                ? [vscode.window.activeTextEditor.document.uri]
                : [];
        if (uris.length === 0) {
          void vscode.window.showInformationMessage(
            "请在资源管理器里右键选择文件/文件夹，或先打开一个文件，再执行「添加到知识库」。"
          );
          return;
        }
        await vscode.window.withProgress(
          {
            location: vscode.ProgressLocation.Notification,
            title: "EZCode 正在索引知识库…",
            cancellable: true,
          },
          async (_progress, token) => {
            const ac = new AbortController();
            token.onCancellationRequested(() => ac.abort());
            const msg = await knowledge.indexUris(uris, ac.signal);
            void vscode.window.showInformationMessage(msg);
          }
        );
      }
    ),
    vscode.commands.registerCommand("ezcode.rebuildKnowledge", async () => {
      const docs = await knowledge.listDocs();
      if (docs.length === 0) {
        void vscode.window.showInformationMessage(
          "知识库为空，无需重建。请先用「添加到知识库」索引文件。"
        );
        return;
      }
      const root = vscode.workspace.workspaceFolders?.[0]?.uri.fsPath;
      if (!root) return;
      await vscode.window.withProgress(
        {
          location: vscode.ProgressLocation.Notification,
          title: "EZCode 正在重建知识库索引…",
          cancellable: true,
        },
        async (_progress, token) => {
          const ac = new AbortController();
          token.onCancellationRequested(() => ac.abort());
          const uris = docs.map((d) =>
            vscode.Uri.file(`${root}/${d}`)
          );
          const msg = await knowledge.indexUris(uris, ac.signal);
          void vscode.window.showInformationMessage(`重建完成。${msg}`);
        }
      );
    }),
    vscode.commands.registerCommand("ezcode.clearKnowledge", async () => {
      const confirm = await vscode.window.showWarningMessage(
        "确定清空当前工作区的知识库索引吗？此操作不可撤销。",
        { modal: true },
        "清空"
      );
      if (confirm !== "清空") return;
      await knowledge.clear();
      void vscode.window.showInformationMessage("知识库已清空。");
    })
  );
}

export function deactivate(): void {
  // 无需清理：subscriptions 由 VS Code 自动释放。
}
