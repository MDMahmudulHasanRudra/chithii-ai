"use client";

import { useCallback, useEffect, useRef, useState } from "react";
import { ApiError, api } from "@/lib/api";

const REQUEST_TIMEOUT_MS = 20_000;

/** Turns any thrown value into one plain sentence for the user. */
export function errorText(err: unknown, fallback: string): string {
  if (err instanceof ApiError) {
    // api() falls back to "500 Internal Server Error" when the reply has no message of its own.
    return err.message.startsWith(String(err.status))
      ? `${fallback} (Server error ${err.status}.)`
      : err.message;
  }
  if (err instanceof DOMException && err.name === "AbortError") {
    return `${fallback} The server did not answer in time.`;
  }
  // fetch() reports every network failure as a TypeError.
  if (err instanceof TypeError) return `${fallback} The server cannot be reached.`;
  return err instanceof Error && err.message ? err.message : fallback;
}

/**
 * Loads one GET endpoint and, with an interval, keeps it fresh. Requests never overlap, polling
 * stops while the tab is hidden, and the last good data stays when a request fails.
 */
export function useRemote<T>(
  path: string,
  fallback: string,
  interval: number | ((data: T | null) => number) = 0
): {
  data: T | null;
  error: string | null;
  loadedAt: number | null;
  /** Resolves with data requested after the call, or null when that request failed. */
  refresh: () => Promise<T | null>;
} {
  const [data, setData] = useState<T | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [loadedAt, setLoadedAt] = useState<number | null>(null);
  const intervalRef = useRef(interval);
  const refreshRef = useRef<() => Promise<T | null>>(async () => null);

  useEffect(() => {
    intervalRef.current = interval;
  });

  useEffect(() => {
    let alive = true;
    let timer: ReturnType<typeof setTimeout> | undefined;
    let controller: AbortController | null = null;
    let current: Promise<T | null> | null = null;
    let queued: Promise<T | null> | null = null;
    let latest: T | null = null;

    const start = (): Promise<T | null> => {
      clearTimeout(timer);
      const request = new AbortController();
      controller = request;
      const deadline = setTimeout(() => request.abort(), REQUEST_TIMEOUT_MS);

      current = api<T>(path, { signal: request.signal })
        .then((value) => {
          if (alive) {
            latest = value;
            setData(value);
            setError(null);
            setLoadedAt(Date.now());
          }
          return value;
        })
        .catch((err: unknown) => {
          if (alive) setError(errorText(err, fallback));
          return null;
        })
        .finally(() => {
          clearTimeout(deadline);
          current = null;
          schedule();
        });

      return current;
    };

    const schedule = () => {
      clearTimeout(timer);
      const wait = intervalRef.current;
      const delay = typeof wait === "function" ? wait(latest) : wait;
      if (alive && delay > 0 && !document.hidden) timer = setTimeout(() => void start(), delay);
    };

    const refresh = (): Promise<T | null> => {
      if (!alive) return Promise.resolve(null);
      if (!current) return start();
      queued ??= current.then(() => {
        queued = null;
        return alive ? start() : null;
      });
      return queued;
    };

    const onVisibility = () => {
      if (document.hidden) clearTimeout(timer);
      else if (intervalRef.current && !current) void start();
    };

    refreshRef.current = refresh;
    void start();
    document.addEventListener("visibilitychange", onVisibility);

    return () => {
      alive = false;
      clearTimeout(timer);
      controller?.abort();
      document.removeEventListener("visibilitychange", onVisibility);
    };
  }, [path, fallback]);

  const refresh = useCallback(() => refreshRef.current(), []);

  return { data, error, loadedAt, refresh };
}
