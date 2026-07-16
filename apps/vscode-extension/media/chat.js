/*
 * EZCode 聊天面板前端逻辑（运行在 webview 沙箱内）。
 *
 * 消费扩展 -> UI 的消息（agent 事件、审批请求、就绪状态），
 * 增量渲染对话；把用户操作（发送、审批、取消）回传给扩展。
 * 无框架，纯 DOM 操作，保持轻量与零依赖。
 */

(function () {
  "use strict";

  const vscode = acquireVsCodeApi();

  const messagesEl = document.getElementById("messages");
  const statusEl = document.getElementById("status-bar");
  const inputEl = document.getElementById("input");
  const sendBtn = document.getElementById("send-btn");
  const cancelBtn = document.getElementById("cancel-btn");
  const contextBarEl = document.getElementById("context-bar");
  const atBtn = document.getElementById("at-btn");
  const sessionSelectEl = document.getElementById("session-select");
  const newSessionBtn = document.getElementById("new-session-btn");
  const deleteSessionBtn = document.getElementById("delete-session-btn");
  const planEl = document.getElementById("plan-panel");
  const activeFileEl = document.getElementById("active-file");
  const jumpBtn = document.getElementById("jump-latest");

  // 知识库管理面板元素。
  const knowledgeBtn = document.getElementById("knowledge-btn");
  const knowledgePanel = document.getElementById("knowledge-panel");
  const knowledgeClose = document.getElementById("knowledge-close");
  const knowledgeMeta = document.getElementById("knowledge-meta");
  const knowledgeAutoCheck = document.getElementById("knowledge-auto-check");
  const knowledgeDocs = document.getElementById("knowledge-docs");
  const kpAdd = document.getElementById("kp-add");
  const kpRebuild = document.getElementById("kp-rebuild");
  const kpClear = document.getElementById("kp-clear");

  /** 当前正在流式追加的 assistant 消息 body 元素。 */
  let streamingBody = null;
  /**
   * 当前正在流式追加的「思考过程」区的 body 元素（推理模型的 reasoning）。
   * 思考流先于正文到达；正文开始或本条消息结束时收尾（折叠 + 停转）。
   */
  let streamingReasoning = null;
  /** callId -> 工具卡片元素，便于回填结果。 */
  const toolCards = new Map();
  /**
   * 用户消息序号计数：第 0 条 user、第 1 条 user……
   * 「编辑并重发」用它告诉后端要截断到哪条 user 之前。
   */
  let userMsgCount = 0;
  /**
   * 智能滚动开关：仅当视口贴近底部时才自动跟随流式输出；
   * 用户向上翻看历史时置 false，避免被强行拽回底部。
   */
  let stickToBottom = true;
  /**
   * 最近一次收到的检查点索引集（有文件改动、可恢复的 user 回合 index）。
   * 缓存下来，好让流式新增的 user 消息也能即时套用恢复按钮的显隐。
   */
  let lastCheckpoints = new Set();

  /**
   * 操作条与代码块按钮用的内联 SVG 图标。集中定义，保持按钮生成处简洁。
   * 每个都是 14×14 currentColor 路径，随主题前景色走。
   */
  const ICONS = {
    copy: '<svg viewBox="0 0 16 16" width="13" height="13" aria-hidden="true"><path fill="currentColor" d="M4 2.75A1.75 1.75 0 0 1 5.75 1h5.5A1.75 1.75 0 0 1 13 2.75v7A1.75 1.75 0 0 1 11.25 11.5h-5.5A1.75 1.75 0 0 1 4 9.75v-7Zm1.75-.25a.25.25 0 0 0-.25.25v7c0 .138.112.25.25.25h5.5a.25.25 0 0 0 .25-.25v-7a.25.25 0 0 0-.25-.25h-5.5ZM3 5.5a.75.75 0 0 0-.75.75v7c0 .966.784 1.75 1.75 1.75h5.5a.75.75 0 0 0 0-1.5h-5.5a.25.25 0 0 1-.25-.25v-7A.75.75 0 0 0 3 5.5Z"/></svg>',
    regenerate: '<svg viewBox="0 0 16 16" width="13" height="13" aria-hidden="true"><path fill="currentColor" d="M8 3a5 5 0 1 0 4.546 2.914.75.75 0 1 1 1.364-.628A6.5 6.5 0 1 1 8 1.5V.31a.25.25 0 0 1 .43-.173l1.72 1.75a.25.25 0 0 1 0 .35l-1.72 1.75A.25.25 0 0 1 8 3.81V3Z"/></svg>',
    edit: '<svg viewBox="0 0 16 16" width="13" height="13" aria-hidden="true"><path fill="currentColor" d="M11.013 1.427a1.75 1.75 0 0 1 2.474 0l1.086 1.086a1.75 1.75 0 0 1 0 2.474l-8.61 8.61c-.21.21-.47.364-.756.445l-3.251.93a.75.75 0 0 1-.927-.928l.929-3.25c.081-.286.235-.547.445-.758l8.61-8.61Zm1.414 1.06a.25.25 0 0 0-.354 0L10.811 3.75l1.439 1.44 1.263-1.263a.25.25 0 0 0 0-.354l-1.086-1.086ZM11.189 6.25 9.75 4.81l-6.286 6.287a.25.25 0 0 0-.064.108l-.558 1.953 1.953-.558a.249.249 0 0 0 .108-.064L11.189 6.25Z"/></svg>',
    check: '<svg viewBox="0 0 16 16" width="13" height="13" aria-hidden="true"><path fill="currentColor" d="M13.78 4.22a.75.75 0 0 1 0 1.06l-6.5 6.5a.75.75 0 0 1-1.06 0l-3-3a.75.75 0 1 1 1.06-1.06L6.75 10.19l5.97-5.97a.75.75 0 0 1 1.06 0Z"/></svg>',
    restore: '<svg viewBox="0 0 16 16" width="13" height="13" aria-hidden="true"><path fill="currentColor" d="M2.5 2a.75.75 0 0 1 .75.75v2.036A6.5 6.5 0 1 1 1.5 8.75a.75.75 0 0 1 1.5 0A5 5 0 1 0 4.2 5.25h2.05a.75.75 0 0 1 0 1.5h-3.75A.75.75 0 0 1 1.75 6V2.75A.75.75 0 0 1 2.5 2Z"/></svg>',
  };

  // ---- 渲染辅助 ----

  /** 视口是否已贴近底部（阈值内视为"在底部"）。 */
  function isNearBottom(threshold) {
    const gap =
      messagesEl.scrollHeight - messagesEl.scrollTop - messagesEl.clientHeight;
    return gap <= (threshold == null ? 100 : threshold);
  }

  function scrollToBottom() {
    messagesEl.scrollTop = messagesEl.scrollHeight;
  }

  /** 流式输出时的滚动：只在"贴底"状态才跟随，否则保持用户当前位置。 */
  function autoScroll() {
    if (stickToBottom) scrollToBottom();
  }

  /** 更新"跳到最新"浮动按钮的显隐（仅在未贴底时显示）。 */
  function updateJumpButton() {
    if (!jumpBtn) return;
    jumpBtn.hidden = stickToBottom;
  }

  function addMessage(role, text) {
    const wrap = document.createElement("div");
    wrap.className = `msg ${role}`;

    const roleEl = document.createElement("div");
    roleEl.className = "role";
    roleEl.textContent = role === "user" ? "你" : "EZCode";

    const body = document.createElement("div");
    body.className = "body";
    // 累积的原始文本存在 dataset 上，assistant 消息按 Markdown 渲染，
    // user 消息保持纯文本（避免用户输入被当作标记）。
    body.dataset.raw = text || "";
    if (role === "assistant") {
      body.innerHTML = renderMarkdown(body.dataset.raw);
      decorateCodeBlocks(body);
    } else {
      body.textContent = body.dataset.raw;
      // user 消息带序号：编辑并重发时用它告诉后端截断到哪条 user 之前。
      wrap.dataset.userIndex = String(userMsgCount++);
    }

    wrap.appendChild(roleEl);
    wrap.appendChild(body);
    wrap.appendChild(buildMsgActions(role, wrap, body));
    messagesEl.appendChild(wrap);
    scrollToBottom();
    return body;
  }

  /**
   * 构造消息底部的 hover 操作条。
   *  - assistant：复制、重新生成（仅对"最后一条 assistant"有意义，但为简洁
   *    对所有 assistant 都提供——后端 regenerate 总是重跑最后一轮）；
   *  - user：复制、编辑并重发（把该气泡切成可编辑输入框，确认后截断重跑）。
   */
  function buildMsgActions(role, wrap, body) {
    const bar = document.createElement("div");
    bar.className = "msg-actions";

    const copyBtn = actionButton("复制", ICONS.copy, () => {
      copyText(body.dataset.raw || "");
      flashButton(copyBtn, "已复制");
    });
    bar.appendChild(copyBtn);

    if (role === "assistant") {
      const regenBtn = actionButton("重新生成", ICONS.regenerate, () => {
        // 与后端 regenerate（丢弃最后一条 user 之后的产物）对齐：
        // 先在 UI 移除最后一条 user 之后的全部内容（含本回答与中间工具卡片），
        // 再驱动后端重跑。这样重新生成不会在旧回答下叠加。
        const lastUser = lastUserMessage();
        if (lastUser) removeMessagesAfter(lastUser);
        vscode.postMessage({ type: "regenerate" });
      });
      bar.appendChild(regenBtn);
    } else if (role === "user") {
      const editBtn = actionButton("编辑并重发", ICONS.edit, () => {
        beginEditMessage(wrap, body);
      });
      bar.appendChild(editBtn);
      // 恢复到此处：默认隐藏，仅当后端告知"该回合有文件改动"时才显示
      // （见 applyCheckpoints）。点击 = 让后端还原文件 + 回退对话到该回合前。
      const restoreBtn = actionButton("恢复到此处（撤销之后的改动）", ICONS.restore, () => {
        const index = Number(wrap.dataset.userIndex);
        vscode.postMessage({ type: "restore-checkpoint", index });
      });
      restoreBtn.classList.add("restore-btn");
      restoreBtn.hidden = true;
      bar.appendChild(restoreBtn);
    }
    return bar;
  }

  /**
   * 根据后端推来的"有文件改动的回合 index 集"，显示/隐藏各 user 消息上的
   * 恢复按钮。只有产生过文件改动的回合才值得恢复，否则按钮无意义。
   */
  function applyCheckpoints(indices) {
    lastCheckpoints = new Set((indices || []).map(Number));
    const users = messagesEl.querySelectorAll(".msg.user");
    for (const wrap of users) {
      const btn = wrap.querySelector(".restore-btn");
      if (!btn) continue;
      btn.hidden = !lastCheckpoints.has(Number(wrap.dataset.userIndex));
    }
  }

  /** 生成一个带图标 + 提示的操作小按钮。 */
  function actionButton(title, svg, onClick) {
    const btn = document.createElement("button");
    btn.className = "msg-action-btn";
    btn.title = title;
    btn.setAttribute("aria-label", title);
    btn.innerHTML = svg;
    btn.onclick = onClick;
    return btn;
  }

  /** 按钮点击后短暂显示反馈文字（如"已复制"），随后恢复图标。 */
  function flashButton(btn, label) {
    const original = btn.innerHTML;
    btn.textContent = label;
    btn.classList.add("flashed");
    setTimeout(() => {
      btn.innerHTML = original;
      btn.classList.remove("flashed");
    }, 1200);
  }

  /** 复制文本到剪贴板（webview 内优先用 clipboard API，失败退回 execCommand）。 */
  function copyText(text) {
    if (navigator.clipboard && navigator.clipboard.writeText) {
      navigator.clipboard.writeText(text).catch(() => fallbackCopy(text));
    } else {
      fallbackCopy(text);
    }
  }

  function fallbackCopy(text) {
    const ta = document.createElement("textarea");
    ta.value = text;
    ta.style.position = "fixed";
    ta.style.opacity = "0";
    document.body.appendChild(ta);
    ta.select();
    try {
      document.execCommand("copy");
    } catch {
      /* 忽略：webview 沙箱可能禁用 */
    }
    document.body.removeChild(ta);
  }

  /**
   * 把一条 user 消息切换成可编辑态：气泡替换为 textarea + 确认/取消。
   * 确认时读取 userIndex，发 edit-resend 给后端（截断 + 重跑），并移除该气泡
   * 之后的所有消息（旧回答已作废）。
   */
  function beginEditMessage(wrap, body) {
    if (wrap.querySelector(".edit-box")) return; // 已在编辑
    const index = Number(wrap.dataset.userIndex);
    const original = body.dataset.raw || "";

    const box = document.createElement("div");
    box.className = "edit-box";

    const ta = document.createElement("textarea");
    ta.className = "edit-textarea";
    ta.value = original;

    const actions = document.createElement("div");
    actions.className = "edit-actions";
    const confirm = document.createElement("button");
    confirm.textContent = "重发";
    confirm.onclick = () => {
      const text = ta.value.trim();
      if (text.length === 0) return;
      // 移除本气泡之后的所有消息（旧回答作废）；本气泡文本更新为新内容。
      removeMessagesAfter(wrap);
      body.dataset.raw = text;
      body.textContent = text;
      box.remove();
      wrap.classList.remove("editing");
      vscode.postMessage({ type: "edit-resend", index, text });
    };
    const cancel = document.createElement("button");
    cancel.className = "secondary";
    cancel.textContent = "取消";
    cancel.onclick = () => {
      box.remove();
      wrap.classList.remove("editing");
    };
    actions.appendChild(confirm);
    actions.appendChild(cancel);

    box.appendChild(ta);
    box.appendChild(actions);
    wrap.classList.add("editing");
    body.after(box);
    ta.focus();
    ta.setSelectionRange(ta.value.length, ta.value.length);
    autoGrowEl(ta);
    ta.addEventListener("input", () => autoGrowEl(ta));
  }

  /** 返回 DOM 中最后一条 user 消息元素（供重新生成定位截断点）。 */
  function lastUserMessage() {
    const users = messagesEl.querySelectorAll(".msg.user");
    return users.length > 0 ? users[users.length - 1] : null;
  }

  /** 移除某条消息之后（DOM 顺序）的所有兄弟消息/工具卡片。 */
  function removeMessagesAfter(wrap) {
    let n = wrap.nextElementSibling;
    while (n) {
      const next = n.nextElementSibling;
      // 被移除的 user 消息要回收计数，保持 userMsgCount 与 DOM 一致。
      if (n.classList.contains("msg") && n.classList.contains("user")) {
        userMsgCount = Math.max(userMsgCount - 1, 0);
      }
      n.remove();
      n = next;
    }
    // 清计划面板（旧任务作废）。
    renderPlan([]);
    toolCards.clear();
    streamingBody = null;
    streamingReasoning = null;
  }

  /**
   * 给已渲染的 assistant 消息体里的代码块加"复制"按钮。
   * 代码文本从 <code> 的 textContent 取（已是解码后的原文）。
   */
  function decorateCodeBlocks(body) {
    const pres = body.querySelectorAll("pre.code");
    for (const pre of pres) {
      if (pre.querySelector(".code-copy")) continue;
      const btn = document.createElement("button");
      btn.className = "code-copy";
      btn.title = "复制代码";
      btn.setAttribute("aria-label", "复制代码");
      btn.innerHTML = ICONS.copy;
      btn.onclick = () => {
        const code = pre.querySelector("code");
        copyText(code ? code.textContent : pre.textContent);
        flashButton(btn, "已复制");
      };
      pre.appendChild(btn);
    }
  }

  /** 让任意 textarea 随内容自适应高度（编辑框复用）。 */
  function autoGrowEl(el) {
    el.style.height = "auto";
    el.style.height = Math.min(el.scrollHeight, 240) + "px";
  }

  /** 向 assistant 消息体追加文本增量并重新渲染 Markdown。 */
  function appendMarkdown(body, delta) {
    body.dataset.raw = (body.dataset.raw || "") + delta;
    body.innerHTML = renderMarkdown(body.dataset.raw);
  }

  // ---- 轻量 Markdown 渲染（先转义再解析，防 XSS，无第三方依赖） ----

  function escapeHtml(s) {
    return s
      .replace(/&/g, "&amp;")
      .replace(/</g, "&lt;")
      .replace(/>/g, "&gt;");
  }

  /** 处理行内标记：行内代码、粗体、斜体。输入须已 HTML 转义。 */
  function renderInline(s) {
    return s
      .replace(/`([^`]+)`/g, "<code>$1</code>")
      .replace(/\*\*([^*]+)\*\*/g, "<strong>$1</strong>")
      .replace(/(^|[^*])\*([^*]+)\*/g, "$1<em>$2</em>");
  }

  /**
   * 覆盖高频场景：围栏代码块、标题、无序/有序列表、段落。
   * 刻意保持精简——不追求完整 CommonMark，够聊天渲染即可。
   */
  function renderMarkdown(src) {
    const lines = escapeHtml(src).split("\n");
    let html = "";
    let inCode = false;
    let codeBuf = [];
    let listType = null; // "ul" | "ol" | null

    function closeList() {
      if (listType) {
        html += `</${listType}>`;
        listType = null;
      }
    }

    for (const line of lines) {
      const fence = line.match(/^```(.*)$/);
      if (fence) {
        if (inCode) {
          html += `<pre class="code"><code>${codeBuf.join("\n")}</code></pre>`;
          codeBuf = [];
          inCode = false;
        } else {
          closeList();
          inCode = true;
        }
        continue;
      }
      if (inCode) {
        codeBuf.push(line);
        continue;
      }

      const heading = line.match(/^(#{1,4})\s+(.*)$/);
      if (heading) {
        closeList();
        const level = heading[1].length + 2; // # -> h3，避免过大
        html += `<h${level}>${renderInline(heading[2])}</h${level}>`;
        continue;
      }

      const ul = line.match(/^\s*[-*]\s+(.*)$/);
      if (ul) {
        if (listType !== "ul") {
          closeList();
          html += "<ul>";
          listType = "ul";
        }
        html += `<li>${renderInline(ul[1])}</li>`;
        continue;
      }

      const ol = line.match(/^\s*\d+\.\s+(.*)$/);
      if (ol) {
        if (listType !== "ol") {
          closeList();
          html += "<ol>";
          listType = "ol";
        }
        html += `<li>${renderInline(ol[1])}</li>`;
        continue;
      }

      if (line.trim().length === 0) {
        closeList();
        continue;
      }

      closeList();
      html += `<p>${renderInline(line)}</p>`;
    }

    if (inCode) {
      // 代码块尚未闭合（流式中途），先渲染已有内容。
      html += `<pre class="code"><code>${codeBuf.join("\n")}</code></pre>`;
    }
    closeList();
    return html;
  }

  function ensureStreamingBody() {
    if (!streamingBody) {
      streamingBody = addMessage("assistant", "");
    }
    return streamingBody;
  }

  /**
   * 确保存在一个「思考过程」可折叠块并返回其正文元素。
   * 思考流先于正文到达，块会插在即将出现的 assistant 气泡前面。
   * 结构：<details class="reasoning" open> <summary> 思考中…/已思考 Xs </summary>
   *        <div class="reasoning-body"> …思考文本… </div> </details>
   */
  function ensureReasoningBlock() {
    if (streamingReasoning) return streamingReasoning;

    const details = document.createElement("details");
    details.className = "reasoning streaming";
    details.open = true;
    details.dataset.start = String(Date.now());

    const summary = document.createElement("summary");
    summary.className = "reasoning-summary";
    const spin = document.createElement("span");
    spin.className = "reasoning-spinner";
    const label = document.createElement("span");
    label.className = "reasoning-label";
    label.textContent = "思考中…";
    summary.appendChild(spin);
    summary.appendChild(label);
    details.appendChild(summary);

    const body = document.createElement("div");
    body.className = "reasoning-body";
    details.appendChild(body);

    messagesEl.appendChild(details);
    streamingReasoning = body;
    return streamingReasoning;
  }

  /** 向思考块追加纯文本增量（保留换行，不做 Markdown 渲染）。 */
  function appendReasoning(body, delta) {
    body.dataset.raw = (body.dataset.raw || "") + delta;
    body.textContent = body.dataset.raw;
  }

  /**
   * 思考流收尾：停转 spinner、把标题改成「已思考 Xs」、自动折叠。
   * 正文开始（首个 text-delta）或本条消息结束时调用。
   */
  function finalizeReasoning() {
    if (!streamingReasoning) return;
    const details = streamingReasoning.closest("details.reasoning");
    if (details) {
      details.classList.remove("streaming");
      const start = Number(details.dataset.start || "0");
      const secs = start > 0 ? Math.max(1, Math.round((Date.now() - start) / 1000)) : 0;
      const label = details.querySelector(".reasoning-label");
      if (label) label.textContent = secs > 0 ? `已思考 ${secs}s` : "已思考";
      const spin = details.querySelector(".reasoning-spinner");
      if (spin) spin.remove();
      details.open = false; // 答案开始，自动折叠（用户可点开重看）
    }
    streamingReasoning = null;
  }

  function addToolCard(call, requiresApproval) {
    const card = document.createElement("div");
    card.className = "tool-card";

    const head = document.createElement("div");
    head.className = "tool-head";

    // 生命周期状态图标：running 时由 CSS 渲染成旋转的 spinner，
    // 其余状态用 setToolCardState 写入字形（○ / ✓ / ✗ / ⊘）。
    const icon = document.createElement("span");
    icon.className = "tool-state-icon";
    head.appendChild(icon);

    const name = document.createElement("span");
    name.className = "tool-name";
    name.textContent = call.name;
    head.appendChild(name);

    const label = document.createElement("span");
    label.className = "tool-state-label";
    head.appendChild(label);

    card.appendChild(head);

    const args = document.createElement("pre");
    args.textContent = JSON.stringify(call.arguments, null, 2);
    card.appendChild(args);

    messagesEl.appendChild(card);
    toolCards.set(call.id, card);
    // 初始状态：需确认 → 待确认；否则直接进入执行中。
    setToolCardState(card, requiresApproval ? "pending" : "running");
    autoScroll();
    return card;
  }

  /**
   * 切换工具卡片的生命周期状态，同步样式类、状态图标与文案。
   *   pending 待确认 · running 执行中 · success 完成 · error 失败 · stopped 已停止
   */
  function setToolCardState(card, state) {
    card.classList.remove("pending", "running", "success", "error", "stopped");
    card.classList.add(state);
    const icon = card.querySelector(".tool-state-icon");
    const label = card.querySelector(".tool-state-label");
    const MAP = {
      pending: { glyph: "○", text: "待确认" },
      running: { glyph: "", text: "执行中…" }, // 空字形 → CSS 显示 spinner
      success: { glyph: "✓", text: "完成" },
      error: { glyph: "✗", text: "失败" },
      stopped: { glyph: "⊘", text: "已停止" },
    };
    const m = MAP[state] || MAP.running;
    if (icon) icon.textContent = m.glyph;
    if (label) label.textContent = m.text;
  }

  function setToolResult(callId, content, isError) {
    const card = toolCards.get(callId);
    if (!card) return;
    setToolCardState(card, isError ? "error" : "success");
    const result = document.createElement("div");
    result.className = "tool-result";
    result.textContent = truncate(content, 500);
    card.appendChild(result);
    // 移除可能存在的审批操作条。
    const approval = card.querySelector(".approval");
    if (approval) approval.remove();
    autoScroll();
  }

  /** 把仍处于待确认/执行中的工具卡片标记为"已停止"（用户中断整轮时）。 */
  function markPendingToolsStopped() {
    for (const card of toolCards.values()) {
      if (
        card.classList.contains("running") ||
        card.classList.contains("pending")
      ) {
        setToolCardState(card, "stopped");
        const approval = card.querySelector(".approval");
        if (approval) approval.remove();
      }
    }
  }

  /** 在（被停止的）流式消息末尾追加一个轻量"已停止"标记。 */
  function markStopped(body) {
    if (!body || body.querySelector(".stopped-note")) return;
    const note = document.createElement("div");
    note.className = "stopped-note";
    note.textContent = "— 已停止 —";
    body.appendChild(note);
  }

  /**
   * 出错时在消息流末尾插入一条错误横幅，带"重试"按钮。
   * 重试 = 丢弃最后一条 user 之后的产物并重跑（复用 regenerate 语义）。
   */
  function showErrorBanner(detail) {
    const banner = document.createElement("div");
    banner.className = "error-banner";

    const msg = document.createElement("div");
    msg.className = "error-banner-msg";
    msg.textContent = "⚠ " + (detail || "请求出错，请重试");
    banner.appendChild(msg);

    const retry = document.createElement("button");
    retry.className = "secondary";
    retry.textContent = "重试";
    retry.onclick = () => {
      banner.remove();
      const lastUser = lastUserMessage();
      if (lastUser) removeMessagesAfter(lastUser);
      vscode.postMessage({ type: "regenerate" });
    };
    banner.appendChild(retry);

    messagesEl.appendChild(banner);
    autoScroll();
  }

  function truncate(s, n) {
    return s.length > n ? s.slice(0, n) + " …" : s;
  }

  function setStatus(text) {
    statusEl.textContent = text;
  }

  function setBusy(busy) {
    sendBtn.hidden = busy;
    cancelBtn.hidden = !busy;
    inputEl.disabled = busy;
  }

  // ---- 处理扩展 -> UI 消息 ----

  function handleAgentEvent(event) {
    switch (event.type) {
      case "reasoning-delta":
        appendReasoning(ensureReasoningBlock(), event.delta);
        autoScroll();
        break;
      case "text-delta":
        // 正文开始 → 思考流收尾（折叠 + 停转），再另起答案气泡。
        finalizeReasoning();
        appendMarkdown(ensureStreamingBody(), event.delta);
        autoScroll();
        break;
      case "message-complete":
        // 一条 assistant 消息结束：流式中 appendMarkdown 反复重渲染会冲掉
        // 代码块复制按钮，故此刻补一次。随后另起气泡。
        finalizeReasoning();
        if (streamingBody) decorateCodeBlocks(streamingBody);
        streamingBody = null;
        break;
      case "tool-call-start":
        // 思考后直接调工具（无正文）时，思考流也在此收尾。
        finalizeReasoning();
        addToolCard(event.call, event.requiresApproval);
        break;
      case "tool-call-end":
        setToolResult(event.callId, event.content, event.isError);
        break;
      case "plan-updated":
        renderPlan(event.steps);
        break;
      case "status":
        handleStatus(event.status, event.detail);
        break;
    }
  }

  // ---- 多步规划面板 ----

  /** 用最新的计划快照重绘规划面板；空计划则隐藏。 */
  function renderPlan(steps) {
    if (!planEl) return;
    if (!steps || steps.length === 0) {
      planEl.hidden = true;
      planEl.innerHTML = "";
      return;
    }

    const doneCount = steps.filter((s) => s.status === "done").length;
    const head = document.createElement("div");
    head.className = "plan-head";
    head.textContent = `执行计划（${doneCount}/${steps.length}）`;

    const list = document.createElement("ol");
    list.className = "plan-list";
    for (const s of steps) {
      const li = document.createElement("li");
      li.className = "plan-step " + s.status;
      const mark = document.createElement("span");
      mark.className = "plan-mark";
      mark.textContent =
        s.status === "done" ? "✓" : s.status === "in_progress" ? "▸" : "○";
      const txt = document.createElement("span");
      txt.className = "plan-text";
      txt.textContent = s.text;
      li.appendChild(mark);
      li.appendChild(txt);
      list.appendChild(li);
    }

    planEl.innerHTML = "";
    planEl.appendChild(head);
    planEl.appendChild(list);
    planEl.hidden = false;
  }

  function handleStatus(status, detail) {
    switch (status) {
      case "thinking":
        setStatus("思考中…");
        setBusy(true);
        break;
      case "calling-tool":
        setStatus("执行工具中…");
        setBusy(true);
        break;
      case "awaiting-approval":
        setStatus("等待你确认操作…");
        break;
      case "done":
        setStatus("");
        setBusy(false);
        finalizeReasoning();
        streamingBody = null;
        break;
      case "cancelled":
        setStatus("已取消。");
        setBusy(false);
        // 保留已流出的部分输出，只在末尾标记"已停止"；
        // 把仍在待确认/执行中的工具卡片一并收尾为"已停止"。
        finalizeReasoning();
        markStopped(streamingBody);
        markPendingToolsStopped();
        streamingBody = null;
        break;
      case "error":
        // 状态栏保持简洁，详情放进可重试的错误横幅。
        setStatus("");
        setBusy(false);
        finalizeReasoning();
        markStopped(streamingBody);
        markPendingToolsStopped();
        streamingBody = null;
        showErrorBanner(detail);
        break;
    }
  }

  function handleApprovalRequest(callId, toolName, argsText) {
    const card = toolCards.get(callId);
    if (!card) return;

    const bar = document.createElement("div");
    bar.className = "approval";

    const approve = document.createElement("button");
    approve.textContent = "允许";
    approve.onclick = () => {
      vscode.postMessage({ type: "approve", callId, approved: true });
      bar.remove();
      // 允许后立即进入"执行中"，给出即时反馈（结果回填时再转成功/失败）。
      setToolCardState(card, "running");
    };

    const deny = document.createElement("button");
    deny.className = "secondary";
    deny.textContent = "拒绝";
    deny.onclick = () => {
      vscode.postMessage({ type: "approve", callId, approved: false });
      bar.remove();
      // 拒绝的操作会以 isError 结果回填，这里先标记为已停止避免停留在待确认。
      setToolCardState(card, "stopped");
    };

    bar.appendChild(approve);
    bar.appendChild(deny);
    card.appendChild(bar);
    scrollToBottom();
  }

  function showNotConfigured() {
    const notice = document.createElement("div");
    notice.className = "notice";
    notice.innerHTML =
      "还没配置模型。请打开 <b>设置</b> 填写 <code>ezcode.provider</code> 相关项" +
      "（baseUrl / apiKey / model），即可开始对话。";
    messagesEl.appendChild(notice);
  }

  window.addEventListener("message", (e) => {
    const msg = e.data;
    switch (msg.type) {
      case "agent-event":
        handleAgentEvent(msg.event);
        break;
      case "approval-request":
        handleApprovalRequest(msg.callId, msg.toolName, msg.args);
        break;
      case "ready-state":
        if (!msg.configured) showNotConfigured();
        setStatus(msg.configured ? "" : "");
        break;
      case "user-echo":
        if (msg.text) addMessage("user", msg.text);
        break;
      case "context-added":
        addContextChip(msg.context);
        break;
      case "sessions":
        renderSessions(msg.list);
        break;
      case "load-history":
        loadHistory(msg.messages);
        break;
      case "active-file":
        renderActiveFile(msg.path, msg.inWorkspace);
        break;
      case "knowledge-stats":
        renderKnowledgePanel(msg.stats);
        break;
      case "checkpoints":
        applyCheckpoints(msg.indices);
        break;
      case "fill-input":
        fillInput(msg.text);
        break;
    }
  });

  /** 把文本回填到输入框并聚焦（恢复检查点后把该回合输入还给用户）。 */
  function fillInput(text) {
    inputEl.value = text || "";
    autoGrowEl(inputEl);
    inputEl.focus();
  }

  // ---- 知识库管理面板 ----

  /** 用最新概况重绘知识库面板内容。 */
  function renderKnowledgePanel(stats) {
    if (!knowledgeMeta || !knowledgeDocs) return;

    if (!stats || !stats.available) {
      knowledgeMeta.innerHTML =
        '<span class="kp-empty">未打开工作区，知识库不可用。</span>';
      knowledgeDocs.innerHTML = "";
      return;
    }

    const modeLabel =
      stats.mode === "vector" ? "语义检索（向量）" : "关键词检索（BM25）";
    const modeClass = stats.mode === "vector" ? "mode-vector" : "mode-keyword";
    const modelPart = stats.model ? `　·　模型 ${stats.model}` : "";
    knowledgeMeta.innerHTML =
      `<span class="kp-stat">${stats.docs.length} 个文档 · ${stats.chunkCount} 个片段</span>` +
      `<span class="kp-mode ${modeClass}">${modeLabel}${modelPart}</span>`;

    knowledgeDocs.innerHTML = "";
    if (stats.docs.length === 0) {
      const empty = document.createElement("div");
      empty.className = "kp-empty";
      empty.textContent = "知识库为空。用「添加文件/文件夹」开始索引。";
      knowledgeDocs.appendChild(empty);
      return;
    }

    for (const doc of stats.docs) {
      const row = document.createElement("div");
      row.className = "kp-doc";

      const name = document.createElement("span");
      name.className = "kp-doc-name";
      name.textContent = doc;
      name.title = doc;

      const remove = document.createElement("button");
      remove.className = "icon-btn kp-doc-remove";
      remove.title = "从知识库移除";
      remove.setAttribute("aria-label", "移除 " + doc);
      remove.textContent = "×";
      remove.onclick = () =>
        vscode.postMessage({ type: "knowledge-remove-doc", docId: doc });

      row.appendChild(name);
      row.appendChild(remove);
      knowledgeDocs.appendChild(row);
    }
  }

  function openKnowledgePanel() {
    if (!knowledgePanel) return;
    knowledgePanel.hidden = false;
    vscode.postMessage({ type: "knowledge-request-stats" });
  }

  function closeKnowledgePanel() {
    if (knowledgePanel) knowledgePanel.hidden = true;
  }

  if (knowledgeBtn) knowledgeBtn.onclick = openKnowledgePanel;
  if (knowledgeClose) knowledgeClose.onclick = closeKnowledgePanel;
  if (kpAdd)
    kpAdd.onclick = () => vscode.postMessage({ type: "knowledge-add" });
  if (kpRebuild)
    kpRebuild.onclick = () =>
      vscode.postMessage({ type: "knowledge-rebuild" });
  if (kpClear)
    kpClear.onclick = () => vscode.postMessage({ type: "knowledge-clear" });
  if (knowledgeAutoCheck)
    knowledgeAutoCheck.onchange = () =>
      vscode.postMessage({
        type: "toggle-knowledge",
        enabled: knowledgeAutoCheck.checked,
      });

  // ---- 会话列表 ----

  /** 渲染会话下拉列表。 */
  function renderSessions(list) {
    sessionSelectEl.innerHTML = "";
    for (const s of list) {
      const opt = document.createElement("option");
      opt.value = s.id;
      opt.textContent = s.title;
      if (s.active) opt.selected = true;
      sessionSelectEl.appendChild(opt);
    }
    // 有多个会话时才显示删除按钮。
    deleteSessionBtn.hidden = list.length <= 1;
  }

  /** 用持久化历史重建对话视图。 */
  function loadHistory(messages) {
    messagesEl.innerHTML = "";
    streamingBody = null;
    streamingReasoning = null;
    toolCards.clear();
    // user 消息序号从头开始，与重建的 DOM 对齐（编辑重发用它截断历史）。
    userMsgCount = 0;
    // 切换/加载会话时清空上一会话残留的计划面板。
    renderPlan([]);
    for (const m of messages) {
      addMessage(m.role === "user" ? "user" : "assistant", m.text);
    }
  }

  // ---- 当前文件指示 ----

  /** 渲染"当前正在看的文件"提示；无文件则隐藏。 */
  function renderActiveFile(path, inWorkspace) {
    if (!activeFileEl) return;
    if (!path) {
      activeFileEl.hidden = true;
      activeFileEl.textContent = "";
      return;
    }
    if (inWorkspace === false) {
      activeFileEl.textContent = "◉ 当前文件：" + path + "（工作区外）";
      activeFileEl.title =
        "此文件在工作区之外，发送时会把它的内容直接带给 EZCode（agent 的 read_file 无法越界读取）";
    } else {
      activeFileEl.textContent = "◉ 当前文件：" + path;
      activeFileEl.title = "发送消息时会把此文件路径作为上下文提示给 EZCode";
    }
    activeFileEl.hidden = false;
  }

  // ---- 上下文附件（@文件 / 选区）----

  /** 待发送的上下文引用列表。 */
  const pendingContexts = [];

  function contextLabel(ctx) {
    if (ctx.kind === "selection") {
      return `${ctx.path}:${ctx.startLine}-${ctx.endLine}`;
    }
    return ctx.path;
  }

  function addContextChip(ctx) {
    // 去重：同一文件或同一选区范围不重复添加。
    const label = contextLabel(ctx);
    if (pendingContexts.some((c) => contextLabel(c) === label)) return;
    pendingContexts.push(ctx);

    const chip = document.createElement("span");
    chip.className = "context-chip";
    chip.dataset.label = label;

    const text = document.createElement("span");
    text.textContent = (ctx.kind === "selection" ? "◧ " : "◎ ") + label;
    chip.appendChild(text);

    const remove = document.createElement("button");
    remove.className = "chip-remove";
    remove.textContent = "×";
    remove.title = "移除";
    remove.onclick = () => {
      const idx = pendingContexts.findIndex((c) => contextLabel(c) === label);
      if (idx >= 0) pendingContexts.splice(idx, 1);
      chip.remove();
    };
    chip.appendChild(remove);

    contextBarEl.appendChild(chip);
  }

  function clearContexts() {
    pendingContexts.length = 0;
    contextBarEl.innerHTML = "";
  }

  // ---- 处理用户操作 ----

  function send() {
    const text = inputEl.value.trim();
    if (text.length === 0 && pendingContexts.length === 0) return;
    vscode.postMessage({
      type: "send",
      text,
      contexts: pendingContexts.slice(),
    });
    inputEl.value = "";
    inputEl.style.height = "auto";
    clearContexts();
  }

  sendBtn.onclick = send;
  cancelBtn.onclick = () => vscode.postMessage({ type: "cancel" });
  atBtn.onclick = () => vscode.postMessage({ type: "pick-file" });
  newSessionBtn.onclick = () => vscode.postMessage({ type: "new-chat" });
  sessionSelectEl.onchange = () =>
    vscode.postMessage({ type: "switch-session", id: sessionSelectEl.value });
  deleteSessionBtn.onclick = () => {
    if (sessionSelectEl.value) {
      vscode.postMessage({ type: "delete-session", id: sessionSelectEl.value });
    }
  };

  inputEl.addEventListener("keydown", (e) => {
    if (e.key === "Enter" && !e.shiftKey) {
      e.preventDefault();
      send();
    }
  });

  // 输入框随内容自适应高度（1~8 行），避免固定多行占位又不够写长内容。
  function autoGrow() {
    inputEl.style.height = "auto";
    const max = 8 * 20; // 约 8 行
    inputEl.style.height = Math.min(inputEl.scrollHeight, max) + "px";
  }
  inputEl.addEventListener("input", autoGrow);

  // 用户手动滚动消息区：贴底则恢复自动跟随，离底则停住并露出"跳到最新"。
  messagesEl.addEventListener("scroll", () => {
    stickToBottom = isNearBottom();
    updateJumpButton();
  });

  // "跳到最新"按钮：回到底部并恢复自动跟随。
  if (jumpBtn) {
    jumpBtn.onclick = () => {
      stickToBottom = true;
      scrollToBottom();
      updateJumpButton();
    };
  }

  // 通知扩展 webview 已就绪。
  vscode.postMessage({ type: "ready" });
})();
