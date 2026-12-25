const FENCE = /^[\s>]*(?:(?:[-*+]|\d{1,9}[.)])\s+)*(`{3,}|~{3,})(.*)$/;
const LIST_ITEM = /^(?:[-*+]|\d{1,9}[.)])(?:\s|$)/;
const DEFINITION = /^ {0,3}\[[^\]\n]+\]:/m;

/**
 * Splits Markdown into blocks that render the same alone as together. While an answer streams in,
 * only the last block changes, so the finished ones do not have to be parsed again.
 */
export function splitBlocks(text: string): string[] {
  // Link definitions and footnotes work across the whole text.
  if (DEFINITION.test(text)) return [text];

  const lines = text.split("\n");
  const blocks: string[] = [];
  let start = 0;
  let fence: string | null = null;

  for (let i = 0; i < lines.length; i++) {
    const line = lines[i];

    if (
      fence === null &&
      i > start &&
      lines[i - 1].trim() === "" &&
      line.trim() !== "" &&
      !/^\s/.test(line) &&
      !LIST_ITEM.test(line)
    ) {
      blocks.push(lines.slice(start, i).join("\n"));
      start = i;
    }

    const match = FENCE.exec(line);
    if (!match) continue;
    const [, marks, rest] = match;

    if (fence === null) {
      if (marks[0] === "~" || !rest.includes("`")) fence = marks;
    } else if (marks[0] === fence[0] && marks.length >= fence.length && rest.trim() === "") {
      fence = null;
    }
  }

  blocks.push(lines.slice(start).join("\n"));
  return blocks;
}

/** Only web and mail links. Everything else, including relative paths, becomes plain text. */
export function safeUrl(url: string): string {
  return /^(?:https?:\/\/|mailto:)/i.test(url) ? url : "";
}

const scripts: [RegExp, string][] = [
  [/\p{Script=Bengali}/u, "bn"],
  [/\p{Script=Devanagari}/u, "hi"],
  [/\p{Script=Arabic}/u, "ar"],
  [/[\p{Script=Hiragana}\p{Script=Katakana}]/u, "ja"],
  [/\p{Script=Hangul}/u, "ko"],
  [/\p{Script=Han}/u, "zh"],
];

/**
 * Language tag for text in another script, so that fonts and screen readers do not treat it as
 * English. The first letter decides. Undefined for Latin text: the page language applies.
 */
export function guessLang(text: string): string | undefined {
  const letter = /\p{L}/u.exec(text)?.[0];
  if (!letter) return undefined;
  const lang = scripts.find(([script]) => script.test(letter))?.[1];
  // Japanese often starts with a Han character.
  return lang === "zh" && scripts[3][0].test(text) ? "ja" : lang;
}
