"use client";

import { useEffect } from "react";

/** Not in the DOM types of TypeScript 5 yet. Browsers without it leave on Back without a question. */
type NavigateEvent = Event & { navigationType: string; destination: { url: string } };
declare global {
  interface Window {
    navigation?: EventTarget;
  }
}

let question: string | null = null;

/** For buttons that leave the page: false when the user wants to stay. */
export function confirmLeave() {
  return question === null || window.confirm(question);
}

/** Asks before a link click, Back, reload or tab close while `active` is true. */
export function useLeaveGuard(active: boolean, message: string) {
  useEffect(() => {
    if (!active) return;
    question = message;

    const onUnload = (event: BeforeUnloadEvent) => event.preventDefault();

    // Runs in the capture phase, so a refused click never reaches next/link.
    const onClick = (event: MouseEvent) => {
      if (event.button !== 0 || event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return;
      const link = event.target instanceof Element ? event.target.closest("a[href]") : null;
      if (!(link instanceof HTMLAnchorElement) || link.target === "_blank" || link.download) return;
      if (link.origin !== window.location.origin || link.pathname === window.location.pathname) return;
      if (window.confirm(message)) return;
      event.preventDefault();
      event.stopPropagation();
    };

    const onNavigate = (event: Event) => {
      const { navigationType, destination } = event as NavigateEvent;
      if (navigationType !== "traverse" || !event.cancelable) return;
      if (new URL(destination.url).pathname === window.location.pathname) return;
      if (!window.confirm(message)) event.preventDefault();
    };

    window.navigation?.addEventListener("navigate", onNavigate);
    window.addEventListener("beforeunload", onUnload);
    document.addEventListener("click", onClick, true);
    return () => {
      question = null;
      window.navigation?.removeEventListener("navigate", onNavigate);
      window.removeEventListener("beforeunload", onUnload);
      document.removeEventListener("click", onClick, true);
    };
  }, [active, message]);
}
