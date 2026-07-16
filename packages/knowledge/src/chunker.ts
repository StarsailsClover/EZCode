/**
 * 文档切块（chunking）。
 *
 * RAG 的第一步：把长文档切成若干"块"，每块单独做 embedding 与检索。
 * 切块策略直接影响检索质量——太大则一块里混入无关内容拉低相似度，
 * 太小则语义不完整。这里采用「按行滑窗 + 重叠」的通用策略：
 *  - 按行累积到约 maxChars 字符成一块；
 *  - 相邻块保留 overlapLines 行重叠，避免把一个完整语义（如一个函数、
 *    一个段落）从中间切断后两块都残缺。
 *
 * 刻意保持语言无关：对代码和自然语言文档都用同一套逻辑。等日后要做
 * 更精细的「按语法结构切代码」再单独扩展。
 */

/** 一个文档块。 */
export interface Chunk {
  /** 全局唯一 id：`${docId}#${序号}`。 */
  id: string;
  /** 源文档标识（通常是相对工作区的路径）。 */
  docId: string;
  /** 块的文本内容。 */
  text: string;
  /** 起始行号（从 1 开始，含）。 */
  startLine: number;
  /** 结束行号（从 1 开始，含）。 */
  endLine: number;
}

/** 切块参数。 */
export interface ChunkOptions {
  /** 单块目标最大字符数，默认 1200。 */
  maxChars?: number;
  /** 相邻块重叠的行数，默认 2。 */
  overlapLines?: number;
}

const DEFAULT_MAX_CHARS = 1200;
const DEFAULT_OVERLAP_LINES = 2;

/**
 * 把一份文档切成块。
 * @param docId 源文档标识（相对路径）
 * @param content 文档全文
 */
export function chunkDocument(
  docId: string,
  content: string,
  options: ChunkOptions = {}
): Chunk[] {
  const maxChars = options.maxChars ?? DEFAULT_MAX_CHARS;
  const overlapLines = Math.max(0, options.overlapLines ?? DEFAULT_OVERLAP_LINES);

  const lines = content.split("\n");
  const chunks: Chunk[] = [];

  let seq = 0;
  let startIdx = 0; // 当前块起始行下标（0 基）

  while (startIdx < lines.length) {
    let endIdx = startIdx; // 含
    let charCount = 0;

    // 至少放一行，之后累积到接近 maxChars 或到末尾。
    while (endIdx < lines.length) {
      const lineLen = lines[endIdx].length + 1; // +1 计入换行
      if (endIdx > startIdx && charCount + lineLen > maxChars) break;
      charCount += lineLen;
      endIdx++;
    }
    // endIdx 现在指向"块尾的下一行"，块实际含 [startIdx, endIdx-1]。

    const text = lines.slice(startIdx, endIdx).join("\n").trim();
    if (text.length > 0) {
      chunks.push({
        id: `${docId}#${seq++}`,
        docId,
        text,
        startLine: startIdx + 1,
        endLine: endIdx,
      });
    }

    if (endIdx >= lines.length) break;
    // 下一块起点回退 overlapLines 行，制造重叠；但必须前进至少一行防死循环。
    const nextStart = endIdx - overlapLines;
    startIdx = nextStart > startIdx ? nextStart : endIdx;
  }

  return chunks;
}
