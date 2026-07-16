/**
 * 写文件的 diff 预览。
 *
 * 当 agent 调用 write_file 时，先不落盘，而是打开 VS Code 原生 diff 视图：
 *  - 左侧：磁盘上文件的当前内容（不存在则为空，视作新建）；
 *  - 右侧：agent 提议写入的新内容（承载在只读虚拟文档里）。
 * 用户在侧栏点"允许"后工具才真正执行落盘，从而做到"改代码前先看清改了什么"。
 *
 * 右侧内容用自定义 scheme + TextDocumentContentProvider 承载，
 * 避免在磁盘上产生临时文件。
 */

import * as vscode from "vscode";
import * as path from "node:path";

/** 承载 agent 提议内容的虚拟文档 scheme。 */
const PROPOSAL_SCHEME = "ezcode-proposal";

export class DiffPreview implements vscode.TextDocumentContentProvider {
  /** 虚拟文档 URI 路径 -> 提议内容。 */
  private readonly proposals = new Map<string, string>();
  /** 当前打开的 diff 相关的编辑器，供关闭用。 */
  private lastProposalUri?: vscode.Uri;

  constructor(context: vscode.ExtensionContext) {
    context.subscriptions.push(
      vscode.workspace.registerTextDocumentContentProvider(
        PROPOSAL_SCHEME,
        this
      )
    );
  }

  /** TextDocumentContentProvider：按 URI 返回提议内容。 */
  provideTextDocumentContent(uri: vscode.Uri): string {
    return this.proposals.get(uri.path) ?? "";
  }

  /**
   * 为一次 write_file 调用打开 diff 预览。
   * @param workspaceRoot 工作区根目录
   * @param relPath 相对路径
   * @param proposedContent agent 提议写入的内容
   */
  async show(
    workspaceRoot: string,
    relPath: string,
    proposedContent: string
  ): Promise<void> {
    const absPath = path.resolve(workspaceRoot, relPath);
    const fileUri = vscode.Uri.file(absPath);

    // 提议内容放进虚拟文档，path 用相对路径以便标题可读。
    const proposalUri = vscode.Uri.parse(
      `${PROPOSAL_SCHEME}:/${relPath.replace(/\\/g, "/")}`
    );
    this.proposals.set(proposalUri.path, proposedContent);
    this.lastProposalUri = proposalUri;

    // 判断文件是否已存在，决定左侧用真实文件还是空文档。
    let exists = true;
    try {
      await vscode.workspace.fs.stat(fileUri);
    } catch {
      exists = false;
    }

    const leftUri = exists
      ? fileUri
      : vscode.Uri.parse(`${PROPOSAL_SCHEME}:/__empty__/${relPath}`);
    if (!exists) {
      this.proposals.set(leftUri.path, "");
    }

    const title = exists
      ? `EZCode 提议修改：${relPath}`
      : `EZCode 提议新建：${relPath}`;

    await vscode.commands.executeCommand(
      "vscode.diff",
      leftUri,
      proposalUri,
      title,
      { preview: true, preserveFocus: true }
    );
  }

  /** 关闭最近打开的 diff 预览（审批结束后调用），并清理虚拟内容。 */
  async close(): Promise<void> {
    if (!this.lastProposalUri) return;
    const key = this.lastProposalUri.path;
    this.proposals.delete(key);
    this.proposals.delete(`/__empty__${key}`);
    this.lastProposalUri = undefined;
    // 不强制关闭编辑器，避免误关用户其它标签；VS Code 会在内容失效时自然处理。
  }
}
