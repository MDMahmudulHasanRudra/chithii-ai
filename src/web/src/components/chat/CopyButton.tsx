"use client";

import { useEffect, useRef, useState } from "react";
import { Icon } from "@/components/ui";

/** The clipboard API only exists on https and localhost, but the console is often opened by IP. */
async function copyText(text: string): Promise<boolean> {
  try {
    await navigator.clipboard.writeText(text);
    return true;
  } catch {
    const previous = document.activeElement;
    const area = document.createElement("textarea");
    area.value = text;
    area.readOnly = true;
    area.style.cssText = "position:fixed;top:0;left:0;opacity:0;font-size:16px";
    document.body.append(area);
    area.select();
    const copied = document.execCommand("copy");
    area.remove();
    if (previous instanceof HTMLElement) previous.focus({ preventScroll: true });
    return copied;
  }
}

export function CopyButton({
  text,
  label,
  className = "",
}: {
  text: string;
  /** What is copied, for screen readers: "Copy message". */
  label: string;
  className?: string;
}) {
  const [state, setState] = useState<"idle" | "copied" | "failed">("idle");
  const timer = useRef<ReturnType<typeof setTimeout>>(undefined);

  useEffect(() => () => clearTimeout(timer.current), []);

  async function copy() {
    setState((await copyText(text)) ? "copied" : "failed");
    clearTimeout(timer.current);
    timer.current = setTimeout(() => setState("idle"), 1600);
  }

  return (
    <button
      type="button"
      onClick={copy}
      className={`inline-flex items-center justify-center gap-1 rounded px-1 font-mono text-[11px] text-muted transition-[color,opacity] hover:text-fg pointer-coarse:min-h-10 pointer-coarse:min-w-10 ${className}`}
    >
      <Icon name={state === "copied" ? "check" : "copy"} className="h-3 w-3" />
      <span aria-live="polite">
        {state === "copied" ? "Copied" : state === "failed" ? "Copy failed" : "Copy"}
      </span>
      {state === "idle" && <span className="sr-only"> {label}</span>}
    </button>
  );
}
