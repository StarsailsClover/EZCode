/**
 * 影子 Git —— 用一个独立的 git 仓库对整个工作区做“回合快照”，
 * 从而让检查点/回滚能覆盖任意来源的文件改动（write_file 之外，也含
 * run_command 里的 shell 脚本、构建产物、批量重命名等）。
 *
 * 关键设计（Cline / Cursor 同路数）：
 *  - git-dir 放在扩展全局存储里（globalStorage/shadow-git/<workspace 哈希>），
 *    work-tree 指向真实工作区。这样影子仓库与用户自己的 .git 完全隔离，
 *    互不干扰，也不会把 .ezcode/ 之类污染进用户版本库。
 *  - 每个用户回合开始时 `git add -A && git commit`，把当前整树状态存成一个
 *    commit（回合“开始前”的快照）。
 *  - 回滚到某回合 = `git reset --hard <commit>` + `git clean -fd`，把工作区
 *    整体还原到那一刻（含新增文件的删除、被改文件的还原、被删文件的恢复）。
 *
 * 所有命令都用 spawn 传数组参数（不过 shell），天然免命令注入。
 * git 不可用（未安装）时 ensureInit 返回 false，上层据此降级。
 */

import { spawn } from "node:child_process";
import * as fs from "node:fs/promises";
import * as path from "node:path";

/** 一条 git 命令的执行结果。 */
interface GitResult {
  code: number;
  stdout: string;
  stderr: string;
  /** 进程无法启动（如 git 未安装）时带上错误。 */
  spawnError?: Error;
}

/** 写入影子仓库 info/exclude 的忽略规则：跳过重型/生成/无关目录。 */
const EXCLUDE_PATTERNS = [
  ".git/",
  ".ezcode/",
  "node_modules/",
  ".venv/",
  "venv/",
  "__pycache__/",
  ".mypy_cache/",
  ".pytest_cache/",
  "dist/",
  "out/",
  "build/",
  "target/",
  ".next/",
  ".nuxt/",
  ".cache/",
  ".gradle/",
  ".idea/",
  ".vscode-test/",
  "*.log",
  ".DS_Store",
  "Thumbs.db",
];

export class ShadowGit {
  /** ensureInit 的结果缓存（避免重复探测/初始化）。 */
  private ready?: boolean;

  constructor(
    private readonly gitDir: string,
    private readonly workTree: string
  ) {}

  /**
   * 确保影子仓库可用：探测 git → 初始化仓库（首次）→ 写忽略规则与基础配置。
   * 返回 true 表示可用。git 未安装或初始化失败时返回 false（上层降级）。
   * 结果缓存，多次调用只做一次真正的工作。
   */
  async ensureInit(): Promise<boolean> {
    if (this.ready !== undefined) return this.ready;
    this.ready = await this.doInit();
    return this.ready;
  }

  private async doInit(): Promise<boolean> {
    // 1) 探测 git 是否可用。
    const ver = await this.exec(["--version"]);
    if (ver.spawnError || ver.code !== 0) return false;

    // 2) 已初始化过（gitDir/HEAD 存在）就只刷新忽略规则。
    const headPath = path.join(this.gitDir, "HEAD");
    let alreadyInit = false;
    try {
      await fs.access(headPath);
      alreadyInit = true;
    } catch {
      alreadyInit = false;
    }

    if (!alreadyInit) {
      await fs.mkdir(this.gitDir, { recursive: true });
      const init = await this.git(["init"]);
      if (init.code !== 0) return false;
      // 基础配置：关掉换行符/文件模式转换与自动 gc，Windows 放开长路径，
      // 避免快照产生无谓 diff 或在深路径项目上失败。
      await this.git(["config", "core.autocrlf", "false"]);
      await this.git(["config", "core.fileMode", "false"]);
      await this.git(["config", "core.longpaths", "true"]);
      await this.git(["config", "gc.auto", "0"]);
    }

    // 3) 写忽略规则到 info/exclude（不落到工作区，纯影子仓库私有）。
    try {
      const infoDir = path.join(this.gitDir, "info");
      await fs.mkdir(infoDir, { recursive: true });
      await fs.writeFile(
        path.join(infoDir, "exclude"),
        EXCLUDE_PATTERNS.join("\n") + "\n",
        "utf-8"
      );
    } catch {
      // 忽略规则写失败不致命（大不了快照慢些），继续。
    }

    return true;
  }

  /**
   * 把当前整个工作区提交成一个快照 commit，返回其完整哈希。
   * 用 --allow-empty，即使无改动也产出一个 commit（保证每回合都有锚点）。
   * 失败返回 undefined。
   */
  async commit(message: string): Promise<string | undefined> {
    const add = await this.git(["add", "-A"]);
    if (add.code !== 0) return undefined;
    // 用 -c 注入身份，免依赖用户全局 git 配置；关掉签名避免卡在 gpg。
    const commit = await this.git([
      "-c",
      "user.name=EZCode",
      "-c",
      "user.email=ezcode@local",
      "-c",
      "commit.gpgsign=false",
      "commit",
      "--allow-empty",
      "--no-verify",
      "-m",
      message,
    ]);
    if (commit.code !== 0) return undefined;
    const head = await this.git(["rev-parse", "HEAD"]);
    if (head.code !== 0) return undefined;
    return head.stdout.trim() || undefined;
  }

  /**
   * 两个 commit 之间是否有文件差异（用于判定某回合到底改没改文件）。
   * `git diff --quiet a b`：无差异退出 0，有差异退出 1。
   */
  async differs(a: string, b: string): Promise<boolean> {
    const r = await this.git(["diff", "--quiet", a, b]);
    return r.code !== 0;
  }

  /**
   * 某 commit 与“当前工作区”之间发生变化的文件相对路径列表。
   * 用于最后一个回合（改动还在工作区未提交）的判定，以及回滚前统计文件数。
   */
  async changedSince(commit: string): Promise<string[]> {
    // 先把未跟踪/未暂存的改动纳入索引对比范围。
    await this.git(["add", "-A"]);
    const r = await this.git(["diff", "--name-only", commit]);
    if (r.code !== 0) return [];
    return r.stdout
      .split("\n")
      .map((s) => s.trim())
      .filter((s) => s.length > 0);
  }

  /**
   * 把工作区整体还原到指定 commit：reset --hard 还原被改/被删的文件，
   * clean -fd 删除该 commit 之后新增的（未忽略的）文件与空目录。
   * 二者结合即“工作区回到该 commit 时刻”。
   */
  async resetTo(commit: string): Promise<boolean> {
    const reset = await this.git(["reset", "--hard", commit]);
    if (reset.code !== 0) return false;
    // 不加 -x：保留被忽略的（node_modules 等），只清未跟踪的新文件。
    await this.git(["clean", "-fd"]);
    return true;
  }

  /** 带 git-dir / work-tree 的仓库命令。 */
  private git(args: string[]): Promise<GitResult> {
    return this.exec([
      "--git-dir",
      this.gitDir,
      "--work-tree",
      this.workTree,
      ...args,
    ]);
  }

  /** 裸执行 git（不注入 git-dir，用于 --version 探测）。 */
  private exec(args: string[]): Promise<GitResult> {
    return new Promise<GitResult>((resolve) => {
      let child;
      try {
        child = spawn("git", args, { cwd: this.workTree });
      } catch (err) {
        resolve({
          code: -1,
          stdout: "",
          stderr: "",
          spawnError: err instanceof Error ? err : new Error(String(err)),
        });
        return;
      }

      let stdout = "";
      let stderr = "";
      child.stdout.on("data", (d: Buffer) => {
        stdout += d.toString();
      });
      child.stderr.on("data", (d: Buffer) => {
        stderr += d.toString();
      });
      child.on("error", (err) => {
        resolve({ code: -1, stdout, stderr, spawnError: err });
      });
      child.on("close", (code) => {
        resolve({ code: code ?? -1, stdout, stderr });
      });
    });
  }
}
