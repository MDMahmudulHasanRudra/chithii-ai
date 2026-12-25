"use client";

import { useRef, useState } from "react";
import { api } from "@/lib/api";
import type { InferenceStatus } from "@/lib/types";
import { errorText, useRemote } from "@/components/admin/remote";

export type ModelPhase = "unknown" | "loading" | "stopping" | "ready" | "failed" | "off";

type StatusReply = { status: InferenceStatus; log: string[] };

export function phaseOf(status: InferenceStatus | null | undefined): ModelPhase {
  if (!status) return "unknown";
  if (status.running) return status.ready ? "ready" : "loading";
  return status.lastError ? "failed" : "off";
}

/**
 * The state of the model process, plus load and unload. The status endpoint decides what is shown:
 * a load can outlive its own request when a proxy gives up waiting.
 */
export function useInference() {
  const [target, setTarget] = useState<{ id: string; name: string } | null>(null);
  const [stopping, setStopping] = useState(false);
  const [actionError, setActionError] = useState<string | null>(null);
  const loadLock = useRef(false);
  const stopLock = useRef(false);
  const stoppedByUser = useRef(false);

  const { data, error, loadedAt, refresh } = useRemote<StatusReply>(
    "/api/models/status",
    "Could not read the model status.",
    (reply) => (target || stopping || phaseOf(reply?.status) === "loading" ? 2_000 : 10_000)
  );

  const status = data?.status ?? null;
  const phase: ModelPhase = stopping ? "stopping" : target ? "loading" : phaseOf(status);
  const modelId = target ? target.id : (status?.modelId ?? null);
  const modelName = target ? target.name : (status?.modelSlug ?? null);

  async function load(model: { id: string; name: string }) {
    if (loadLock.current || stopLock.current) return;
    loadLock.current = true;
    stoppedByUser.current = false;
    setTarget(model);
    setActionError(null);

    let failure: string | null = null;
    try {
      const request = api(`/api/models/${model.id}/load`, { method: "POST" });
      void refresh();
      await request;
    } catch (err) {
      failure = errorText(err, `Could not load ${model.name}.`);
    }

    const latest = (await refresh())?.status;
    const underWay = latest?.running && latest.modelId === model.id;
    if (failure && !underWay && !stoppedByUser.current && failure !== latest?.lastError) {
      setActionError(failure);
    }
    setTarget(null);
    loadLock.current = false;
  }

  async function unload() {
    if (stopLock.current) return;
    stopLock.current = true;
    stoppedByUser.current = true;
    setStopping(true);
    setActionError(null);

    try {
      await api("/api/models/unload", { method: "POST" });
    } catch (err) {
      setActionError(errorText(err, "Could not unload the model."));
    }

    await refresh();
    setStopping(false);
    stopLock.current = false;
  }

  return {
    status,
    log: data?.log ?? [],
    phase,
    modelId,
    modelName,
    /** Loading or stopping: no other model can be started now. */
    busy: phase === "loading" || phase === "stopping",
    error,
    actionError,
    loadedAt,
    refresh,
    load,
    unload,
  };
}
