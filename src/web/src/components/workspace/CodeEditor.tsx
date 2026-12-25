"use client";

import { useCallback, useMemo } from "react";
import CodeMirror from "@uiw/react-codemirror";
import type { Extension } from "@codemirror/state";
import { EditorView } from "@codemirror/view";
import { javascript } from "@codemirror/lang-javascript";
import { html } from "@codemirror/lang-html";
import { css } from "@codemirror/lang-css";
import { json } from "@codemirror/lang-json";
import { markdown } from "@codemirror/lang-markdown";
import { python } from "@codemirror/lang-python";
import { oneDark } from "@codemirror/theme-one-dark";

function languageFor(path: string): Extension[] {
  const extension = path.split(".").pop()?.toLowerCase() ?? "";

  switch (extension) {
    case "js":
    case "jsx":
    case "mjs":
    case "cjs":
      return [javascript({ jsx: true })];
    case "ts":
    case "tsx":
      return [javascript({ jsx: true, typescript: true })];
    case "html":
    case "htm":
      return [html()];
    case "css":
      return [css()];
    case "json":
      return [json()];
    case "md":
    case "markdown":
      return [markdown()];
    case "py":
      return [python()];
    default:
      return [];
  }
}

const surface = EditorView.theme({
  "&": {
    height: "100%",
    backgroundColor: "transparent",
    fontSize: "12.5px",
  },
  ".cm-scroller": {
    fontFamily: "var(--font-jetbrains), ui-monospace, monospace",
    lineHeight: "1.65",
  },
  ".cm-gutters": {
    backgroundColor: "transparent",
    borderRight: "1px solid var(--color-line)",
    color: "var(--color-muted)",
  },
  ".cm-activeLine": { backgroundColor: "rgba(34, 197, 94, 0.055)" },
  ".cm-activeLineGutter": { backgroundColor: "transparent" },
  "&.cm-focused": { outline: "none" },
  ".cm-selectionBackground, &.cm-focused .cm-selectionBackground": {
    backgroundColor: "rgba(34, 197, 94, 0.22)",
  },
});

// Kept outside the component: a new object on every render makes the editor rebuild itself.
const setup = {
  autocompletion: false,
  foldGutter: true,
  bracketMatching: true,
  highlightActiveLine: true,
  highlightActiveLineGutter: false,
};

/** Render it with `key={path}`: a shared editor would let Undo bring back text of another file. */
export default function CodeEditor({
  path,
  value,
  readOnly,
  onChange,
}: {
  path: string;
  value: string;
  readOnly: boolean;
  /** Must be a stable function. */
  onChange: (path: string, value: string) => void;
}) {
  const extensions = useMemo(
    () => [
      ...languageFor(path),
      EditorView.lineWrapping,
      EditorView.contentAttributes.of({
        "aria-label": `Editor for ${path}. Press Escape, then Tab, to leave it.`,
      }),
      surface,
    ],
    [path]
  );
  const change = useCallback((next: string) => onChange(path, next), [onChange, path]);

  return (
    <div className="ws-editor h-full min-h-0 overflow-hidden">
      <CodeMirror
        value={value}
        height="100%"
        theme={oneDark}
        extensions={extensions}
        onChange={change}
        readOnly={readOnly}
        basicSetup={setup}
      />
    </div>
  );
}
