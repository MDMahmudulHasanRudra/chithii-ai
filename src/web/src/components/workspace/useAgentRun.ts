"use client";

import { useCallback, useEffect, useRef, useState } from "react";
import { ApiError, api } from "@/lib/api";
import type { WorkspaceChange, WorkspacePlanItem, WorkspaceRun, WorkspaceStep } from "@/lib/types";
import { addStep, readRunEvents, type RunEvent } from "@/components/workspace/runStream";

const activeStatuses: WorkspaceRun["status"][] = ["Queued", "Planning", "AwaitingPlanApproval", "Running"];
const LIVE_TEXT_LIMIT = 4_000;
const MAX_RETRY_DELAY_MS = 15_000;
const STOP_AGAIN_AFTER_MS = 15_000;

export function isRunActive(status: WorkspaceRun["status"]): boolean {
  return activeStatuses.includes(status);
}

type RunDetails = { run: WorkspaceRun; steps: WorkspaceStep[] };
type Pending = { kind: "stop" | "approve"; runId: string };

const loadRun = (runId: string, signal?: AbortSignal) =>
  api<RunDetails>(`/api/workspace/runs/${runId}`, { signal });

function pause(ms: number, signal: AbortSignal): Promise<void> {
  return new Promise((resolve) => {
    const timer = setTimeout(resolve, ms);
    signal.addEventListener(
      "abort",
      () => {
        clearTimeout(timer);
        resolve();
      },
      { once: true }
    );
  });
}

/**
 * One agent run and its live events. `onFiles` gets the change the agent just made, or nothing when
 * any file may have changed (after a reconnect and at the end of a run).
 */
export function useAgentRun(onFiles: (change?: WorkspaceChange) => void) {
  const [run, setRun] = useState<WorkspaceRun | null>(null);
  const [steps, setSteps] = useState<WorkspaceStep[]>([]);
  const [liveText, setLiveText] = useState("");
  const [reconnecting, setReconnecting] = useState(false);
  const [starting, setStarting] = useState(false);
  const [pending, setPending] = useState<Pending | null>(null);

  const watcher = useRef<AbortController | null>(null);
  const onFilesRef = useRef(onFiles);
  const startLock = useRef(false);
  const actionLock = useRef(new Set<string>());

  useEffect(() => {
    onFilesRef.current = onFiles;
  });

  useEffect(() => () => watcher.current?.abort(), []);

  /** Ends the live view of the current run (not the run itself) and starts a new one. */
  const replaceWatcher = useCallback(() => {
    watcher.current?.abort();
    const next = new AbortController();
    watcher.current = next;
    setReconnecting(false);
    setLiveText("");
    return next.signal;
  }, []);

  const show = useCallback((details: RunDetails) => {
    setRun(details.run);
    setSteps(details.steps);
  }, []);

  const follow = useCallback(
    async (runId: string, signal: AbortSignal) => {
      let connections = 0;
      let delay = 1_000;

      const handle = (event: RunEvent) => {
        if (signal.aborted) return;
        switch (event.type) {
          case "snapshot":
            // Every connection starts with the full list of steps, so a reconnect loses nothing.
            show(event.payload);
            setLiveText("");
            setReconnecting(false);
            delay = 1_000;
            if (connections++ > 0) onFilesRef.current();
            break;
          case "delta":
            setLiveText((current) => (current + event.text).slice(-LIVE_TEXT_LIMIT));
            break;
          case "step":
            setSteps((current) => addStep(current, event.payload));
            setLiveText("");
            break;
          case "state":
            setRun((current) => (current ? { ...current, ...event.payload } : current));
            break;
          case "plan":
            setRun((current) => (current ? { ...current, plan: event.payload.files } : current));
            break;
          case "file":
            onFilesRef.current(event.payload.change);
            break;
        }
      };

      while (!signal.aborted) {
        let refused: string | null = null;
        try {
          await readRunEvents(runId, signal, handle);
        } catch (err) {
          if (err instanceof ApiError && err.status < 500) refused = err.message;
        }
        if (signal.aborted) return;

        // The stream is over. The stored run says whether it finished or only the connection broke.
        const latest = await loadRun(runId, signal).catch(() => null);
        if (signal.aborted) return;
        if (latest) show(latest);
        if (latest && !isRunActive(latest.run.status)) {
          setLiveText("");
          setReconnecting(false);
          onFilesRef.current();
          return;
        }
        if (refused && !latest) {
          setRun((current) => (current ? { ...current, status: "Failed", error: refused } : current));
          return;
        }

        setReconnecting(true);
        await pause(delay, signal);
        delay = Math.min(delay * 2, MAX_RETRY_DELAY_MS);
      }
    },
    [show]
  );

  /** Shows a run, and follows it live while it is active. */
  const attach = useCallback(
    async (runId: string) => {
      const signal = replaceWatcher();
      try {
        const details = await loadRun(runId, signal);
        if (signal.aborted) return;
        show(details);
        if (isRunActive(details.run.status)) void follow(runId, signal);
      } catch (err) {
        if (!signal.aborted) throw err;
      }
    },
    [replaceWatcher, show, follow]
  );

  const clear = useCallback(() => {
    replaceWatcher();
    setRun(null);
    setSteps([]);
  }, [replaceWatcher]);

  /** Returns the new run, or null when another start is still being sent. */
  const start = useCallback(
    async (projectPath: string, prompt: string, mode: "chat" | "build"): Promise<WorkspaceRun | null> => {
      if (startLock.current) return null;
      startLock.current = true;
      setStarting(true);
      const before = watcher.current;

      try {
        const created = await api<WorkspaceRun>("/api/workspace/runs", {
          method: "POST",
          json: { projectPath, prompt, mode },
        });
        // Do not take over the panel when the user opened another run or project meanwhile.
        if (watcher.current === before && !before?.signal.aborted) {
          const signal = replaceWatcher();
          show({ run: created, steps: [] });
          void follow(created.id, signal);
        }
        return created;
      } finally {
        startLock.current = false;
        setStarting(false);
      }
    },
    [replaceWatcher, show, follow]
  );

  /** Sends one action for a run at most once; a failed one can be tried again. */
  const once = useCallback(async (action: Pending, send: () => Promise<void>) => {
    const key = `${action.kind}:${action.runId}`;
    if (actionLock.current.has(key)) return;
    actionLock.current.add(key);
    setPending(action);
    try {
      await send();
    } catch (err) {
      actionLock.current.delete(key);
      setPending(null);
      throw err;
    }
  }, []);

  const stop = useCallback(async () => {
    if (!run) return;
    const { id } = run;
    const signal = watcher.current?.signal;
    const action: Pending = { kind: "stop", runId: id };

    await once(action, async () => {
      await api(`/api/workspace/runs/${id}/cancel`, { method: "POST" });
      // A queued run is cancelled right away, without an event.
      const latest = await loadRun(id).catch(() => null);
      if (latest && !signal?.aborted && !isRunActive(latest.run.status)) {
        replaceWatcher();
        show(latest);
      }
      // If the run ignores the request, let the user ask again.
      setTimeout(() => {
        actionLock.current.delete(`stop:${id}`);
        setPending((current) => (current === action ? null : current));
      }, STOP_AGAIN_AFTER_MS);
    });
  }, [run, once, replaceWatcher, show]);

  const approve = useCallback(
    async (files: WorkspacePlanItem[]) => {
      if (!run) return;
      const { id } = run;
      await once({ kind: "approve", runId: id }, async () => {
        await api(`/api/workspace/runs/${id}/plan`, { method: "POST", json: { files } });
        await api(`/api/workspace/runs/${id}/approve`, { method: "POST" });
        setRun((current) => (current?.id === id ? { ...current, plan: files } : current));
      });
    },
    [run, once]
  );

  const mine = pending && pending.runId === run?.id && isRunActive(run.status) ? pending.kind : null;

  return {
    run,
    steps,
    liveText,
    reconnecting,
    starting,
    stopping: mine === "stop",
    approving: mine === "approve" && run?.status === "AwaitingPlanApproval",
    attach,
    clear,
    start,
    stop,
    approve,
  };
}
