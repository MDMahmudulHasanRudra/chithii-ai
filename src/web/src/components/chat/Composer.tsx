"use client";

import { useLayoutEffect, type RefObject } from "react";
import { Icon, btn, input } from "@/components/ui";
import { guessLang } from "./text";

const MAX_HEIGHT = 200;

export function Composer({
  fieldRef,
  draft,
  onDraft,
  onSend,
  onStop,
  streaming,
  canSend,
  placeholder,
}: {
  fieldRef: RefObject<HTMLTextAreaElement | null>;
  draft: string;
  onDraft: (value: string) => void;
  onSend: () => void;
  onStop: () => void;
  streaming: boolean;
  canSend: boolean;
  placeholder: string;
}) {
  useLayoutEffect(() => {
    const field = fieldRef.current;
    if (!field) return;
    field.style.height = "auto";
    // scrollHeight leaves out the border.
    const height = field.scrollHeight + field.offsetHeight - field.clientHeight;
    field.style.height = `${Math.min(height, MAX_HEIGHT)}px`;
    field.style.overflowY = height > MAX_HEIGHT ? "auto" : "hidden";
  }, [draft, fieldRef]);

  function onKeyDown(event: React.KeyboardEvent<HTMLTextAreaElement>) {
    // While an input method is composing (Bangla, Chinese, ...), these keys belong to it.
    // Safari reports the closing Enter only through key code 229.
    if (event.nativeEvent.isComposing || event.keyCode === 229) return;

    if (event.key === "Escape" && streaming) {
      event.preventDefault();
      onStop();
      return;
    }

    if (event.key !== "Enter" || event.shiftKey) return;
    // On-screen keyboards have no Shift+Enter, so there Enter makes a new line.
    const touch = window.matchMedia("(pointer: coarse)").matches;
    if (touch && !event.ctrlKey && !event.metaKey) return;

    event.preventDefault();
    onSend();
  }

  return (
    <div>
      <div className="flex items-end gap-2">
        <textarea
          ref={fieldRef}
          className={`${input} min-h-[2.6rem] resize-none py-2.5 leading-snug`}
          rows={1}
          aria-label="Message"
          placeholder={placeholder}
          dir="auto"
          lang={guessLang(draft)}
          value={draft}
          onChange={(event) => onDraft(event.target.value)}
          onKeyDown={onKeyDown}
        />
        {streaming ? (
          <button
            key="stop"
            type="button"
            className={`${btn.ghost} h-[2.6rem] shrink-0 !text-fg`}
            // The second click of a double click on Send lands here: ignore it.
            onClick={(event) => {
              if (event.detail < 2) onStop();
            }}
          >
            <Icon name="stop" className="h-3.5 w-3.5" />
            Stop
          </button>
        ) : (
          <button
            key="send"
            type="button"
            className={`${btn.primary} h-[2.6rem] shrink-0 px-4`}
            onClick={onSend}
            disabled={!canSend || !draft.trim()}
          >
            <Icon name="arrow" className="h-4 w-4" />
            <span className="sr-only">Send</span>
          </button>
        )}
      </div>
      <p className="mt-1.5 hidden px-0.5 text-[11px] text-muted sm:block pointer-coarse:hidden">
        {streaming ? "Esc to stop" : "Enter to send, Shift+Enter for a new line"}
      </p>
    </div>
  );
}
