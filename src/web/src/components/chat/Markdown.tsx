"use client";

import { Fragment, memo } from "react";
import ReactMarkdown, { type Components } from "react-markdown";
import remarkGfm from "remark-gfm";
import { CopyButton } from "./CopyButton";
import { guessLang, safeUrl, splitBlocks } from "./text";

/** Markdown from the model. Raw HTML is shown as text: react-markdown never turns it into elements. */
export const Markdown = memo(function Markdown({ text, live }: { text: string; live: boolean }) {
  return (
    <div className="md" dir="auto" lang={guessLang(text)} data-live={live}>
      {splitBlocks(text).map((block, index) => (
        <Fragment key={index}>
          {index > 0 && "\n"}
          <Block text={block} />
        </Fragment>
      ))}
    </div>
  );
});

type Node = { type: string; value?: string; children?: Node[] };

/** Models write <br> inside table cells, where Markdown has no line break of its own. */
function lineBreaks() {
  return function walk(node: Node) {
    node.children?.forEach((child) => {
      if (child.type === "html" && /^<br\s*\/?>$/i.test(child.value ?? "")) child.type = "break";
      else walk(child);
    });
  };
}

const plugins = [remarkGfm, lineBreaks];

const Block = memo(function Block({ text }: { text: string }) {
  return (
    <ReactMarkdown remarkPlugins={plugins} urlTransform={safeUrl} components={components}>
      {text}
    </ReactMarkdown>
  );
});

const components: Components = {
  // The page title is the h1.
  h1: ({ children }) => <h2>{children}</h2>,
  h2: ({ children }) => <h3>{children}</h3>,
  h3: ({ children }) => <h4>{children}</h4>,
  h4: ({ children }) => <h5>{children}</h5>,
  h5: ({ children }) => <h6>{children}</h6>,
  h6: ({ children }) => <h6>{children}</h6>,
  a: ({ href, children }) =>
    href ? (
      <a href={href} target="_blank" rel="noopener noreferrer">
        {children}
      </a>
    ) : (
      <span>{children}</span>
    ),
  // Not loaded: a model could put private text into an image address and leak it that way.
  img: ({ src, alt }) => (
    <span className="text-muted">
      [Image: {alt || "no description"}
      {typeof src === "string" && src ? ` – ${src}` : ""}]
    </span>
  ),
  table: ({ children }) => (
    <div className="md-table" tabIndex={0} role="region" aria-label="Table">
      <table>{children}</table>
    </div>
  ),
  pre: ({ node, children }) => {
    const code = node?.children[0];
    if (code?.type !== "element") return <pre>{children}</pre>;

    const names = code.properties.className;
    const language = Array.isArray(names)
      ? names.map(String).find((name) => name.startsWith("language-"))
      : undefined;

    return (
      <CodeBlock
        language={language?.slice("language-".length)}
        text={code.children.map((child) => (child.type === "text" ? child.value : "")).join("")}
      />
    );
  },
};

function CodeBlock({ language, text }: { language?: string; text: string }) {
  const code = text.replace(/\n$/, "");

  return (
    <div className="md-code overflow-hidden rounded-lg border border-line bg-shell" dir="ltr" lang="en">
      <div className="flex min-h-8 items-center justify-between gap-3 border-b border-line pl-3 pr-1.5">
        <span className="truncate font-mono text-[11px] text-muted">{language || "code"}</span>
        <CopyButton text={code} label="code" className="shrink-0" />
      </div>
      <pre
        className="overflow-x-auto overscroll-x-contain p-3 font-mono text-[12.5px] leading-relaxed text-fg"
        tabIndex={0}
        role="region"
        aria-label={language ? `${language} code` : "Code"}
      >
        <code>{code}</code>
      </pre>
    </div>
  );
}
