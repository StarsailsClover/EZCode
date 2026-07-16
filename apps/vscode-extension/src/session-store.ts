/**
 * 会话存储：多对话 + 历史持久化。
 *
 * 每个会话保存完整的消息数组（不含 system，system 由运行时按最新提示词重建），
 * 持久化到 VS Code 的 workspaceState —— 因此会话是「按工作区」隔离的，
 * 换一个项目就是另一组对话，符合编码场景的心智。
 *
 * 存储只放可序列化的纯数据，不放 runner/provider 等运行时对象。
 */

import * as vscode from "vscode";
import type { Message } from "@ezcode/shared";

/** 单个会话的持久化结构。 */
export interface Session {
  id: string;
  /** 会话标题，默认取首条用户消息的摘要。 */
  title: string;
  /** 创建时间（毫秒时间戳）。 */
  createdAt: number;
  /** 最后更新时间。 */
  updatedAt: number;
  /** 对话历史（不含 system 消息）。 */
  messages: Message[];
}

/** workspaceState 中会话列表的存储键。 */
const STORAGE_KEY = "ezcode.sessions.v1";

export class SessionStore {
  constructor(private readonly memento: vscode.Memento) {}

  /** 读取全部会话，按更新时间倒序（最近的在前）。 */
  list(): Session[] {
    const sessions = this.memento.get<Session[]>(STORAGE_KEY, []);
    return [...sessions].sort((a, b) => b.updatedAt - a.updatedAt);
  }

  /** 按 id 取会话。 */
  get(id: string): Session | undefined {
    return this.memento.get<Session[]>(STORAGE_KEY, []).find((s) => s.id === id);
  }

  /** 新建一个空会话并持久化，返回它。 */
  create(): Session {
    const now = Date.now();
    const session: Session = {
      id: `s_${now}_${Math.random().toString(36).slice(2, 8)}`,
      title: "新对话",
      createdAt: now,
      updatedAt: now,
      messages: [],
    };
    const all = this.memento.get<Session[]>(STORAGE_KEY, []);
    all.push(session);
    void this.memento.update(STORAGE_KEY, all);
    return session;
  }

  /**
   * 保存某会话的消息历史。标题若仍是默认值，则用首条用户消息自动命名。
   */
  save(id: string, messages: Message[]): void {
    const all = this.memento.get<Session[]>(STORAGE_KEY, []);
    const idx = all.findIndex((s) => s.id === id);
    if (idx < 0) return;
    const session = all[idx];
    session.messages = messages;
    session.updatedAt = Date.now();
    if (session.title === "新对话") {
      const firstUser = messages.find((m) => m.role === "user");
      if (firstUser) {
        session.title = summarize(extractText(firstUser));
      }
    }
    all[idx] = session;
    void this.memento.update(STORAGE_KEY, all);
  }

  /** 删除会话。 */
  delete(id: string): void {
    const all = this.memento
      .get<Session[]>(STORAGE_KEY, [])
      .filter((s) => s.id !== id);
    void this.memento.update(STORAGE_KEY, all);
  }
}

/** 取一条消息里的纯文本内容。 */
function extractText(message: Message): string {
  return message.content
    .filter((b): b is { type: "text"; text: string } => b.type === "text")
    .map((b) => b.text)
    .join(" ");
}

/** 把文本压成短标题。 */
function summarize(text: string): string {
  const clean = text.trim().replace(/\s+/g, " ");
  if (clean.length === 0) return "新对话";
  return clean.length > 30 ? clean.slice(0, 30) + "…" : clean;
}
