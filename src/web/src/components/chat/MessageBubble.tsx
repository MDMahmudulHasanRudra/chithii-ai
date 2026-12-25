"use client";

import { memo, useState } from "react";
import type { ChatDone, ChatMessage } from "@/lib/types";
import { Icon } from "@/components/ui";
import { CopyButton } from "./CopyButton";
import { Markdown } from "./Markdown";
import { guessLang } from "./text";

/** One message. Memoised with plain props, so a streaming answer does not re-render the others. */
export const MessageBubble = memo(function MessageBubble({
  role,
  content,
  reasoning,
  promptTokens,
  completionTokens,
  info,
  waiting,
  onContinue,
}: {
  role: ChatMessage["role"];
  content: string;
  reasoning: string | null;
  promptTokens?: number | null;
  completionTokens?: number | null;
  /** Details that are only known for answers generated in this visit. */
  info?: Partial<ChatDone>;
  /** Set while the answer is being written: what to show until the first word arrives. */
  waiting?: string;
  /** Offered when the answer was cut off. */
  onContinue?: () => void;
}) {
  const live = waiting !== undefined;

  if (role === "user") {
    return (
      <div className="group flex flex-col items-end">
        <div
          dir="auto"
          lang={guessLang(content)}
          className="max-w-[min(42rem,88%)] whitespace-pre-wrap rounded-lg border border-accent/25 bg-accent/[0.09] px-3.5 py-2.5 text-[14px] leading-relaxed text-fg [overflow-wrap:anywhere]"
        >
          {content}
        </div>
        <CopyButton
          text={content}
          label="your message"
          className="mt-1 can-hover:opacity-0 group-hover:opacity-100 focus-visible:opacity-100 pointer-coarse:-my-1.5"
        />
      </div>
    );
  }

  return (
    <div className="group flex gap-2.5">
      <span
        className="mt-0.5 hidden h-6 w-6 shrink-0 place-items-center rounded-md border border-accent/25 bg-accent/10 font-mono text-[10px] font-semibold text-accent sm:grid"
        aria-hidden="true"
      >
        R
      </span>

      <div className="min-w-0 max-w-full sm:max-w-[min(42rem,90%)]">
        {reasoning && <Reasoning text={reasoning} openByDefault={live && !content} />}

        <div className="min-w-0 rounded-lg border border-line bg-base/45 px-3.5 py-2.5 text-[14px] leading-relaxed text-fg">
          {content ? (
            <Markdown text={content} live={live} />
          ) : live ? (
            <span className="flex items-center gap-2 text-muted">
              <span className="h-1.5 w-1.5 rounded-full bg-accent pulse-dot" aria-hidden="true" />
              {waiting}
            </span>
          ) : (
            <span className="text-muted">Stopped before the answer started.</span>
          )}
        </div>

        {!live && (
          <>
            {info?.finishReason === "length" && (
              <p className="mt-1.5 flex flex-wrap items-center gap-x-2.5 gap-y-1 text-[12px] text-warn">
                This answer reached the length limit and was cut off.
                {onContinue && (
                  <button
                    type="button"
                    onClick={onContinue}
                    className="rounded-md border border-warn/35 bg-warn/10 px-2.5 py-1 font-medium transition-colors hover:bg-warn/20 pointer-coarse:min-h-10"
                  >
                    Continue
                  </button>
                )}
              </p>
            )}
            {info?.trimmed && (
              <p className="mt-1.5 text-[12px] text-muted">
                This chat is long, so the oldest messages were left out of this answer.
              </p>
            )}

            <div className="mt-1 flex min-h-5 flex-wrap items-center gap-x-3 px-0.5">
              {!!completionTokens && (
                <p
                  className="font-mono text-[11px] tabular-nums text-muted"
                  title="Tokens read, tokens written, average speed"
                >
                  {[
                    `${promptTokens ?? 0} in`,
                    `${completionTokens} out`,
                    info?.durationMs && `${speed(completionTokens, info.durationMs)} tokens/s`,
                  ]
                    .filter(Boolean)
                    .join(" · ")}
                </p>
              )}
              {content && (
                <CopyButton
                  text={content}
                  label="answer"
                  className="can-hover:opacity-0 group-hover:opacity-100 focus-visible:opacity-100 pointer-coarse:-my-1.5"
                />
              )}
            </div>
          </>
        )}
      </div>
    </div>
  );
});

function speed(tokens: number, durationMs: number): string {
  const perSecond = tokens / (durationMs / 1000);
  return perSecond.toFixed(perSecond < 10 ? 1 : 0);
}

/** Open while the model is still thinking, closed once the answer starts, until the user decides. */
function Reasoning({ text, openByDefault }: { text: string; openByDefault: boolean }) {
  const [choice, setChoice] = useState<boolean | null>(null);
  const open = choice ?? openByDefault;

  return (
    <div className="mb-1.5">
      <button
        type="button"
        onClick={() => setChoice(!open)}
        aria-expanded={open}
        className="flex items-center gap-1 rounded-md border border-line px-2 py-1 text-[11.5px] text-muted transition-colors hover:border-line-strong hover:text-fg pointer-coarse:min-h-10"
      >
        <Icon
          name="chevron"
          className={`h-3 w-3 transition-transform duration-150 ${open ? "rotate-90" : ""}`}
        />
        Reasoning
      </button>
      {open && (
        <div
          dir="auto"
          lang={guessLang(text)}
          tabIndex={0}
          role="region"
          aria-label="Reasoning"
          className="mt-1.5 max-h-56 overflow-auto whitespace-pre-wrap rounded-md border border-line bg-shell p-2.5 text-[12px] leading-relaxed text-muted [overflow-wrap:anywhere]"
        >
          {text}
        </div>
      )}
    </div>
  );
}
