/**
 * The text of a contract (04 §8.1; api/internal/contracts): plain text where a line that starts
 * with "# " is a title, **x** is bold and an empty line ends a paragraph, with fields such as
 * {{cliente.nome}} that the API fills when the sale or the order is printed. Here: the blocks the
 * print and the preview draw, the preview filled with the examples, and the edits of the editor.
 */

export type ContractBlock = { kind: 'title'; text: string } | { kind: 'paragraph'; text: string };

/** A run of a line: bold or not. */
export type ContractRun = { text: string; bold: boolean };

const FIELD = /\{\{\s*([a-zA-Z0-9_.]+)\s*\}\}/g;

/** The text as titles and paragraphs: a "# " line is a title, an empty line ends a paragraph. */
export function contractBlocks(body: string): ContractBlock[] {
  const blocks: ContractBlock[] = [];
  let paragraph: string[] = [];
  const flush = () => {
    if (paragraph.length) blocks.push({ kind: 'paragraph', text: paragraph.join('\n') });
    paragraph = [];
  };
  for (const raw of body.replace(/\r\n/g, '\n').split('\n')) {
    const line = raw.trimEnd();
    if (/^#\s+/.test(line)) {
      flush();
      blocks.push({ kind: 'title', text: line.replace(/^#\s+/, '') });
    } else if (!line.trim()) {
      flush();
    } else {
      paragraph.push(line);
    }
  }
  flush();
  return blocks;
}

/** The runs of a line of text: **x** is bold (an unclosed ** is kept as typed). */
export function contractRuns(text: string): ContractRun[] {
  const runs: ContractRun[] = [];
  const pattern = /\*\*(.+?)\*\*/gs;
  let last = 0;
  for (const match of text.matchAll(pattern)) {
    if (match.index > last) runs.push({ text: text.slice(last, match.index), bold: false });
    runs.push({ text: match[1], bold: true });
    last = match.index + match[0].length;
  }
  if (last < text.length) runs.push({ text: text.slice(last), bold: false });
  return runs;
}

/** The keys of the fields in the text, as written (lower case), once each. */
export function contractFieldKeys(body: string): string[] {
  return [...new Set([...body.matchAll(FIELD)].map((match) => match[1].toLowerCase()))];
}

/** The fields of the text the kind does not have, as written (the API refuses them). */
export function unknownFields(body: string, keys: string[]): string[] {
  const known = new Set(keys);
  return [...new Set([...body.matchAll(FIELD)].filter((match) => !known.has(match[1].toLowerCase())).map((match) => match[0]))];
}

/** What a field without a value prints (contracts.Blank). */
export const BLANK = '________________';

/** The text with each field replaced by its value, by BLANK without one: the preview. */
export function fillContract(body: string, values: Record<string, string>): string {
  return body.replace(FIELD, (_, key: string) => values[key.toLowerCase()]?.trim() || BLANK);
}

/** An edit of the textarea: the new text and where the cursor goes. */
export type TextEdit = { text: string; start: number; end: number };

/** Puts the text at the selection (over it), the cursor after it. */
export function insertAt(value: string, start: number, end: number, text: string): TextEdit {
  const next = value.slice(0, start) + text + value.slice(end);
  return { text: next, start: start + text.length, end: start + text.length };
}

/** Puts ** around the selection (or a placeholder to type over), selecting what is inside. */
export function boldAt(value: string, start: number, end: number): TextEdit {
  const inner = value.slice(start, end) || 'texto';
  const next = value.slice(0, start) + `**${inner}**` + value.slice(end);
  return { text: next, start: start + 2, end: start + 2 + inner.length };
}

/** Makes the line of the cursor a title ("# "), or a paragraph again when it already is one. */
export function titleAt(value: string, start: number): TextEdit {
  const lineStart = value.lastIndexOf('\n', start - 1) + 1;
  const prefix = /^#\s+/.exec(value.slice(lineStart));
  if (prefix) {
    const next = value.slice(0, lineStart) + value.slice(lineStart + prefix[0].length);
    const cursor = Math.max(lineStart, start - prefix[0].length);
    return { text: next, start: cursor, end: cursor };
  }
  const next = value.slice(0, lineStart) + '# ' + value.slice(lineStart);
  return { text: next, start: start + 2, end: start + 2 };
}
