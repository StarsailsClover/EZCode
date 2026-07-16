/**
 * 检查点（Checkpoints / 回滚）管理器。
 *
 * 目标：让用户能把 agent 造成的文件改动“回退到某一时刻”，配合对话历史一起回退，
 * 是 Agent IDE 的关键安全网（agent 连改多文件后可一键还原）。
 *
 * 设计（轻量、不依赖 git）：
 *  - 每个用户回合开始时建一个 checkpoint，打上该 user 消息的 index；
 *  - 回合内每次 write_file 审批通过、真正写盘前，捕获该文件“改动前内容”
 *    （文件不存在记 null，表示还原时应删除它）。同一文件一回合内只记首次
 *    （first-touch-wins：保留回合开始前的原始状态）；
 *  - 回滚到某回合 M：把 userIndex >= M 的所有 checkpoint 里记录的文件，按
 *    userIndex 降序逐个还原（同一文件被多回合改过时，最早那次的 before 最后写、
 *    因而胜出 = 回合 M 开始前的状态），随后丢弃这些 checkpoint（时间线分叉）。
 *
 * 存储放 workspaceState（与 SessionStore 一致，按工作区隔离、扛得住重载）。
 *
 * 两套回滚后端：
 *  - 影子 Git（ShadowGit）可用时：每回合起始把整树提交成一个 commit，其哈希
 *    存进 checkpoint.commit。回滚 = git reset --hard 到该 commit，能覆盖任意
 *    来源的改动（write_file、run_command 里的 shell 脚本、构建产物等）。
 *    此时 mutations 冗余但仍记录（双保险），hasChanges 由回合结束时的 git diff 定。
 *  - 影子 Git 不可用（git 未安装等）时：退回逐文件快照——回合内 write_file
 *    审批通过、写盘前捕获该文件“改动前内容”（mutations），回滚时逐个写回。
 *    此模式只能覆盖 write_file，shell 改动追踪不到（降级局限）。
 * 具体走哪套由上层（chat-panel）按 commit 是否存在决定。
 */

import * as vscode from "vscode";
import * as fs from "node:fs/promises";
import * as path from "node:path";
import type { ShadowGit } from "./shadow-git.js";

/** 一次文件改动的”改动前”快照。 */
interface CheckpointMutation {
  /** 相对工作区根目录的路径（正斜杠）。 */
  relPath: string;
  /** 改动前内容；null 表示改动前文件不存在（还原时删除）。 */
  before: string | null;
}

/** 一个检查点：对应某个用户回合开始前的时刻。 */
interface Checkpoint {
  id: string;
  /** 该检查点所属用户回合的 user 消息 index（0 起）。 */
  userIndex: number;
  /** 该回合用户输入的摘要 / 原文（用于回填输入框）。 */
  label: string;
  ts: number;
  /** 该回合内改动过的文件（首次 before 快照）。逐文件后端回滚依赖它。 */
  mutations: CheckpointMutation[];
  /**
   * 影子 git 后端：该回合”开始前”整树快照的 commit 哈希。
   * 存在则回滚走 git reset --hard 到此 commit（覆盖任意来源的改动）。
   * git 不可用时为 undefined，退回逐文件 mutations。
   */
  commit?: string;
  /**
   * 影子 git 后端：本回合是否真的改了文件（由回合结束时 git diff 判定）。
   * 逐文件后端下为 undefined，此时由 mutations.length 判定。
   * 用于决定 UI 是否给该回合挂”恢复到此处”按钮。
   */
  hasChanges?: boolean;
}

/** 单个会话的检查点集合。 */
interface SessionCheckpoints {
  checkpoints: Checkpoint[];
}

/** 回滚结果。 */
export interface RestoreResult {
  /** 被还原（写回/删除）的文件相对路径。 */
  files: string[];
  /** 该检查点回合的用户输入原文（供回填输入框）。 */
  userText: string;
}

/** workspaceState 存储键。 */
const STORAGE_KEY = "ezcode.checkpoints.v1";

export class CheckpointManager {
  constructor(private readonly memento: vscode.Memento) {}

  private loadAll(): Record<string, SessionCheckpoints> {
    return this.memento.get<Record<string, SessionCheckpoints>>(STORAGE_KEY, {});
  }

  private saveAll(all: Record<string, SessionCheckpoints>): void {
    void this.memento.update(STORAGE_KEY, all);
  }

  private ensureSession(
    all: Record<string, SessionCheckpoints>,
    sessionId: string
  ): SessionCheckpoints {
    if (!all[sessionId]) all[sessionId] = { checkpoints: [] };
    return all[sessionId];
  }

  /**
   * 开一个新检查点（用户回合开始时调用）。
   * 若已存在 userIndex >= 该 index 的检查点（编辑重发导致时间线分叉），先丢弃它们。
   * 返回新检查点 id。
   */
  beginCheckpoint(
    sessionId: string,
    userIndex: number,
    label: string,
    commit?: string
  ): string {
    const all = this.loadAll();
    const sc = this.ensureSession(all, sessionId);
    // 分叉：丢弃该 index 及之后的旧检查点。
    sc.checkpoints = sc.checkpoints.filter((c) => c.userIndex < userIndex);
    const id = `cp_${Date.now()}_${Math.random().toString(36).slice(2, 8)}`;
    sc.checkpoints.push({
      id,
      userIndex,
      label,
      ts: Date.now(),
      mutations: [],
      commit,
    });
    this.saveAll(all);
    return id;
  }

  /** 取某检查点的影子 git commit 哈希（回合结束判定 hasChanges 时用）。 */
  getCommit(sessionId: string, checkpointId: string): string | undefined {
    const sc = this.loadAll()[sessionId];
    if (!sc) return undefined;
    return sc.checkpoints.find((c) => c.id === checkpointId)?.commit;
  }

  /**
   * 回合结束：标记该检查点本回合是否产生了文件改动（影子 git 后端专用）。
   * 上层用 shadowGit.changedSince(commit) 得到布尔值传入。逐文件后端不调用。
   */
  markHasChanges(
    sessionId: string,
    checkpointId: string,
    hasChanges: boolean
  ): void {
    const all = this.loadAll();
    const sc = all[sessionId];
    if (!sc) return;
    const cp = sc.checkpoints.find((c) => c.id === checkpointId);
    if (!cp) return;
    cp.hasChanges = hasChanges;
    this.saveAll(all);
  }

  /**
   * 在 write_file 写盘前捕获文件“改动前内容”，记入指定检查点。
   * 同一文件在同一检查点内只记首次（保留回合开始前的原始状态）。
   */
  async captureBefore(
    sessionId: string,
    checkpointId: string,
    workspaceRoot: string,
    relPath: string
  ): Promise<void> {
    const all = this.loadAll();
    const sc = all[sessionId];
    if (!sc) return;
    const cp = sc.checkpoints.find((c) => c.id === checkpointId);
    if (!cp) return;
    const norm = relPath.replace(/\\/g, "/");
    if (cp.mutations.some((m) => m.relPath === norm)) return; // first-touch-wins

    let before: string | null = null;
    try {
      const abs = path.resolve(workspaceRoot, relPath);
      before = await fs.readFile(abs, "utf-8");
    } catch {
      before = null; // 文件不存在 → 还原时删除
    }
    cp.mutations.push({ relPath: norm, before });
    this.saveAll(all);
  }

  /**
   * 回滚到用户回合 M：还原 userIndex >= M 的所有检查点记录的文件，
   * 随后丢弃这些检查点。返回被还原的文件与该回合用户输入原文。
   * 无对应检查点时返回 undefined。
   */
  async restore(
    sessionId: string,
    workspaceRoot: string,
    userIndex: number,
    shadowGit?: ShadowGit
  ): Promise<RestoreResult | undefined> {
    const all = this.loadAll();
    const sc = all[sessionId];
    if (!sc) return undefined;
    const target = sc.checkpoints.find((c) => c.userIndex === userIndex);
    if (!target) return undefined;

    const restoredFiles = new Set<string>();

    // 后端 A：影子 git。目标回合有 commit 且 git 可用 → 整树 reset 到该
    // commit，覆盖 write_file、shell 脚本、构建产物等任意来源的改动。
    let usedGit = false;
    if (target.commit && shadowGit) {
      // 回滚前先统计将变动的文件（供提示）；再 reset --hard + clean -fd。
      const changed = await shadowGit.changedSince(target.commit);
      const ok = await shadowGit.resetTo(target.commit);
      if (ok) {
        usedGit = true;
        for (const f of changed) restoredFiles.add(f);
      }
    }

    // 后端 B：逐文件快照（git 不可用 / 该回合无 commit）。
    // userIndex 降序：最早的回合最后写、其 before 胜出（= 回合 M 开始前的状态）。
    if (!usedGit) {
      const affected = sc.checkpoints
        .filter((c) => c.userIndex >= userIndex)
        .sort((a, b) => b.userIndex - a.userIndex);
      for (const cp of affected) {
        for (const m of cp.mutations) {
          const abs = path.resolve(workspaceRoot, m.relPath);
          try {
            if (m.before === null) {
              // 改动前不存在 → 删除（若还在）。
              await fs.rm(abs, { force: true });
            } else {
              await fs.mkdir(path.dirname(abs), { recursive: true });
              await fs.writeFile(abs, m.before, "utf-8");
            }
            restoredFiles.add(m.relPath);
          } catch {
            // 单个文件还原失败不阻断其余（例如已被外部删除）。
          }
        }
      }
    }

    // 丢弃 index 及之后的检查点（时间线在此分叉）。
    sc.checkpoints = sc.checkpoints.filter((c) => c.userIndex < userIndex);
    this.saveAll(all);

    return { files: [...restoredFiles], userText: target.label };
  }

  /**
   * 返回”产生了文件改动”的用户回合 index 列表（供 UI 显示恢复按钮）。
   * 影子 git 后端（有 commit）看 hasChanges；逐文件后端看 mutations.length。
   */
  list(sessionId: string): number[] {
    const sc = this.loadAll()[sessionId];
    if (!sc) return [];
    return sc.checkpoints
      .filter((c) =>
        c.commit !== undefined ? c.hasChanges === true : c.mutations.length > 0
      )
      .map((c) => c.userIndex);
  }

  /**
   * 某回合改动的文件数（用于确认对话文案）。逐文件后端返回 mutations 数；
   * 影子 git 后端下 mutations 仅覆盖 write_file，未必等于实际改动数，
   * 故返回 0（上层文案改用”这之后”的措辞，不再承诺精确文件数）。
   */
  fileCount(sessionId: string, userIndex: number): number {
    const sc = this.loadAll()[sessionId];
    if (!sc) return 0;
    const cp = sc.checkpoints.find((c) => c.userIndex === userIndex);
    return cp ? cp.mutations.length : 0;
  }

  /** 最后一个检查点 id（供 regenerate 复用当前回合的检查点）。 */
  lastCheckpointId(sessionId: string): string | undefined {
    const sc = this.loadAll()[sessionId];
    if (!sc || sc.checkpoints.length === 0) return undefined;
    return sc.checkpoints[sc.checkpoints.length - 1]!.id;
  }

  /** 删除会话时清掉其检查点。 */
  clearSession(sessionId: string): void {
    const all = this.loadAll();
    if (all[sessionId]) {
      delete all[sessionId];
      this.saveAll(all);
    }
  }
}
