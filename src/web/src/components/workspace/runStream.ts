import { API_BASE, ApiError } from "@/lib/api";
import type { WorkspaceChange, WorkspacePlanItem, WorkspaceRun, WorkspaceStep } from "@/lib/types";

export type RunEvent =
  | { type: "snapshot"; payload: { run: WorkspaceRun; steps: WorkspaceStep[] } }
  | { type: "delta"; text: string }
  | { type: "step"; payload: WorkspaceStep }
  | {
      type: "state";
      payload: Pick<WorkspaceRun, "status"> &
        Partial<Pick<WorkspaceRun, "error" | "promptTokens" | "completionTokens">>;
    }
  | { type: "plan"; payload: { files: WorkspacePlanItem[] } }
  | { type: "file"; payload: { path?: string; change?: WorkspaceChange } }
  | { type: "done" };

// The server sends a ping every 20 seconds, so a longer silence means the connection is dead.
const SILENCE_LIMIT_MS = 45_000;

/** Adds a step in order. A replayed step has a known id and changes nothing. */
export function addStep(steps: WorkspaceStep[], step: WorkspaceStep): WorkspaceStep[] {
  if (steps.some((item) => item.id === step.id)) return steps;
  return [...steps, step].sort((a, b) => a.index - b.index);
}

/** Splits the buffered text into complete events and the rest that is still coming in. */
export function takeEvents(buffer: string): { events: RunEvent[]; rest: string } {
  const blocks = buffer.split("\n\n");
  const rest = blocks.pop() ?? "";
  const events: RunEvent[] = [];

  for (const block of blocks) {
    const line = block.split("\n").find((value) => value.startsWith("data: "));
    if (!line) continue;
    try {
      events.push(JSON.parse(line.slice(6)) as RunEvent);
    } catch {
      /* a damaged event is dropped; the run is read again when the stream ends */
    }
  }
  return { events, rest };
}

/** Reads the event stream of a run until the server closes it, or throws when it breaks. */
export async function readRunEvents(
  runId: string,
  signal: AbortSignal,
  onEvent: (event: RunEvent) => void
): Promise<void> {
  const connection = new AbortController();
  const stop = () => connection.abort();
  signal.addEventListener("abort", stop, { once: true });
  let watchdog = setTimeout(stop, SILENCE_LIMIT_MS);

  try {
    const response = await fetch(`${API_BASE}/api/workspace/runs/${runId}/events`, {
      credentials: "include",
      cache: "no-store",
      signal: connection.signal,
    });
    if (!response.ok || !response.body) {
      throw new ApiError(response.status, `The live view is not available (error ${response.status}).`);
    }

    const reader = response.body.getReader();
    const decoder = new TextDecoder();
    let buffer = "";

    while (true) {
      const { done, value } = await reader.read();
      if (done || signal.aborted) return;
      clearTimeout(watchdog);
      watchdog = setTimeout(stop, SILENCE_LIMIT_MS);

      const { events, rest } = takeEvents(buffer + decoder.decode(value, { stream: true }));
      buffer = rest;
      events.forEach(onEvent);
    }
  } finally {
    clearTimeout(watchdog);
    signal.removeEventListener("abort", stop);
  }
}
