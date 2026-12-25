"use client";

import type { ReactNode } from "react";
import { relativeTime } from "@/lib/api";
import type { ModelPhase } from "@/components/admin/useInference";
import { Badge, ErrorNote, Icon, Notice, Spinner, btn } from "@/components/ui";

/** Result messages. The live regions stay in the page, so screen readers announce every change. */
export function Messages({ error, notice }: { error: string | null; notice?: string | null }) {
  return (
    <div className={error || notice ? "space-y-2" : "sr-only"}>
      <div role="alert">
        <ErrorNote message={error} />
      </div>
      <div role="status">
        <Notice message={notice ?? null} />
      </div>
    </div>
  );
}

export function Loading({ label }: { label: string }) {
  return (
    <p
      role="status"
      className="flex items-center justify-center gap-2 rounded-lg border border-dashed border-line px-6 py-10 text-[13px] text-muted"
    >
      <Spinner /> {label}
    </p>
  );
}

/** Shown when there is nothing to fall back to. */
export function LoadFailed({ message, onRetry }: { message: string; onRetry: () => unknown }) {
  return (
    <div role="alert" className="rounded-lg border border-danger/35 bg-danger/10 px-6 py-8 text-center">
      <p className="text-[13px] text-fg">{message}</p>
      <button type="button" className={`${btn.ghost} mt-3`} onClick={() => void onRetry()}>
        <Icon name="refresh" className="h-3.5 w-3.5" />
        Try again
      </button>
    </div>
  );
}

/** Small note for data that is still shown although the last refresh failed. */
export function StaleNote({ error, loadedAt }: { error: string | null; loadedAt: number | null }) {
  const stale = error !== null && loadedAt !== null;
  return (
    <p
      role="status"
      className={
        stale
          ? "flex items-start gap-2 rounded-lg border border-warn/30 bg-warn/[0.08] px-3 py-2 text-[12px] text-warn"
          : "sr-only"
      }
    >
      {stale && (
        <>
          <Icon name="warning" className="mt-px h-3.5 w-3.5 shrink-0" />
          <span>
            Connection lost. Showing data from {relativeTime(new Date(loadedAt).toISOString())}. Retrying.
          </span>
        </>
      )}
    </p>
  );
}

const phases: Record<ModelPhase, { label: string; tone: "default" | "good" | "warn" | "bad" }> = {
  unknown: { label: "Checking", tone: "default" },
  loading: { label: "Loading", tone: "warn" },
  stopping: { label: "Stopping", tone: "warn" },
  ready: { label: "Ready", tone: "good" },
  failed: { label: "Failed", tone: "bad" },
  off: { label: "Not loaded", tone: "default" },
};

export function PhaseBadge({ phase }: { phase: ModelPhase }) {
  const { label, tone } = phases[phase];
  const busy = phase === "loading" || phase === "stopping";
  return (
    <Badge tone={tone} dot={!busy}>
      {busy && <Spinner className="h-3 w-3" />}
      {label}
    </Badge>
  );
}

export function phaseTone(phase: ModelPhase) {
  return phases[phase];
}

/** One row of label and value in a definition list. */
export function Metric({
  label,
  value,
  mono = false,
}: {
  label: string;
  value: ReactNode;
  mono?: boolean;
}) {
  return (
    <div className="min-w-0">
      <dt className="text-[11px] uppercase tracking-[0.08em] text-muted">{label}</dt>
      <dd
        className={`mt-1 truncate text-fg/90 ${mono ? "font-mono text-[12px]" : "text-[12.5px]"}`}
        title={typeof value === "string" ? value : undefined}
      >
        {value}
      </dd>
    </div>
  );
}
