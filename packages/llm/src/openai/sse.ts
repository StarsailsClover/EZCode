/**
 * 极简 SSE（Server-Sent Events）解析器。
 * OpenAI 的流式响应是 text/event-stream，每个事件形如：
 *   data: {...json...}\n\n
 * 结束标记为：
 *   data: [DONE]
 *
 * 这里把 fetch 返回的字节流按行缓冲，产出每个 data 负载的字符串。
 * 不依赖任何第三方 SSE 库，保持轻量。
 */

/**
 * 消费一个字节流，异步产出每条 SSE data 负载（不含 "data: " 前缀）。
 * 遇到 [DONE] 时结束。
 */
export async function* parseSSE(
  stream: ReadableStream<Uint8Array>
): AsyncGenerator<string> {
  const reader = stream.getReader();
  const decoder = new TextDecoder();
  let buffer = "";

  try {
    while (true) {
      const { done, value } = await reader.read();
      if (done) break;

      buffer += decoder.decode(value, { stream: true });

      // 按行切分；SSE 事件以空行分隔，但逐行处理 data: 已足够。
      let newlineIndex: number;
      while ((newlineIndex = buffer.indexOf("\n")) !== -1) {
        const line = buffer.slice(0, newlineIndex).trimEnd();
        buffer = buffer.slice(newlineIndex + 1);

        if (line.length === 0) continue;
        if (!line.startsWith("data:")) continue;

        const payload = line.slice("data:".length).trim();
        if (payload === "[DONE]") return;
        yield payload;
      }
    }
  } finally {
    reader.releaseLock();
  }
}
