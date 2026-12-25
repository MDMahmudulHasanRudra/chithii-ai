"use client";

import { useCallback, useEffect, useRef, useState } from "react";

/** Follows new content only while the user is at the bottom, and stops as soon as they scroll up. */
export function useStickToBottom() {
  const boxRef = useRef<HTMLDivElement>(null);
  const following = useRef(true);
  const lastTop = useRef(0);
  const [away, setAway] = useState(false);

  const gap = (box: HTMLElement) => box.scrollHeight - box.scrollTop - box.clientHeight;

  /** Call after the content has changed. */
  const follow = useCallback(() => {
    const box = boxRef.current;
    if (!box) return;
    if (following.current) box.scrollTop = box.scrollHeight;
    setAway(!following.current && gap(box) > 64);
  }, []);

  /** Follow again, whatever the user scrolled to before. */
  const pin = useCallback(() => {
    following.current = true;
    setAway(false);
  }, []);

  const onScroll = useCallback(() => {
    const box = boxRef.current;
    if (!box) return;
    const up = box.scrollTop < lastTop.current - 1;
    lastTop.current = box.scrollTop;

    if (up) following.current = gap(box) < 4;
    else if (gap(box) < 64) following.current = true;
    setAway(!following.current && gap(box) > 64);
  }, []);

  const jump = useCallback(() => {
    const box = boxRef.current;
    if (!box) return;
    pin();
    const calm = window.matchMedia("(prefers-reduced-motion: reduce)").matches;
    box.scrollTo({ top: box.scrollHeight, behavior: calm ? "auto" : "smooth" });
  }, [pin]);

  // A growing text box or a phone keyboard makes the list shorter: stay at the end.
  useEffect(() => {
    const box = boxRef.current;
    if (!box) return;
    const observer = new ResizeObserver(follow);
    observer.observe(box);
    return () => observer.disconnect();
  }, [follow]);

  return { boxRef, away, onScroll, follow, pin, jump };
}
