"use client";

import { useEffect, useRef, useState } from "react";
import { api, formatBytes, relativeTime } from "@/lib/api";
import type { Dashboard, Model } from "@/lib/types";
import { ConfirmDialog } from "@/components/admin/Dialog";
import { HubPanel } from "@/components/admin/HubPanel";
import {
  Loading,
  LoadFailed,
  Messages,
  Metric,
  PhaseBadge,
  StaleNote,
} from "@/components/admin/feedback";
import { errorText, useRemote } from "@/components/admin/remote";
import { useInference } from "@/components/admin/useInference";
import { useLeaveGuard } from "@/components/admin/useLeaveGuard";
import { modelFileError, useModelUpload, type ModelUpload } from "@/components/admin/useModelUpload";
import {
  Badge,
  Card,
  CodeBlock,
  Empty,
  ErrorNote,
  Icon,
  PageHeader,
  Spinner,
  btn,
  td,
  th,
} from "@/components/ui";

const MB = 1024 * 1024;

export default function ModelsPage() {
  const registry = useRemote<Model[]>("/api/models", "Could not load the model list.", 30_000);
  const host = useRemote<Dashboard>("/api/dashboard", "Could not read the memory.", 30_000);
  const inference = useInference();
  const [scanning, setScanning] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const [risky, setRisky] = useState<Model | null>(null);
  const [removing, setRemoving] = useState<Model | null>(null);
  const fileRef = useRef<HTMLInputElement>(null);

  const { upload, start, cancel } = useModelUpload((result) => {
    setError(result.error ?? null);
    setNotice(result.notice ?? null);
    void registry.refresh();
  });
  useLeaveGuard(upload !== null, "A model is still uploading. Leave this page and stop the upload?");

  const { phase, status, busy, modelId, modelName } = inference;
  const models = registry.data;
  const available = models?.filter((model) => model.isEnabled) ?? [];
  const smallest =
    available.length > 1 ? available.reduce((a, b) => (b.sizeBytes < a.sizeBytes ? b : a)) : null;
  const memory = host.data?.system;

  // The list and the free memory change when a load or unload ends.
  const refreshList = registry.refresh;
  const refreshHost = host.refresh;
  useEffect(() => {
    if (phase !== "ready" && phase !== "off" && phase !== "failed") return;
    void refreshList();
    void refreshHost();
  }, [phase, refreshList, refreshHost]);

  function load(model: Model) {
    setError(null);
    setNotice(null);
    void inference.load({ id: model.id, name: model.displayName });
  }

  async function scan() {
    if (scanning) return;
    setScanning(true);
    setError(null);
    setNotice(null);
    try {
      const found = await api<Model[]>("/api/models/scan", { method: "POST" });
      await registry.refresh();
      setNotice(`Scan finished. ${found.length} ${found.length === 1 ? "model" : "models"} in the list.`);
    } catch (err) {
      setError(errorText(err, "Could not scan the models folder."));
    } finally {
      setScanning(false);
    }
  }

  async function remove(model: Model) {
    setError(null);
    setNotice(null);
    const result = await api<{ message: string }>(`/api/models/${model.id}`, { method: "DELETE" });
    setNotice(result.message);
    void registry.refresh();
    void host.refresh();
  }

  async function choose(file: File) {
    setError(null);
    setNotice(null);
    const problem = await modelFileError(file).catch(() => `${file.name} could not be read.`);
    if (problem) {
      setError(problem);
      return;
    }
    const name = file.name.replace(/\.gguf$/i, "").toLowerCase();
    if (available.some((model) => model.displayName.toLowerCase() === name)) {
      setError(`${file.name} is already in the models folder. Rename your file to import it as another model.`);
      return;
    }
    start(file);
  }

  return (
    <div className="space-y-5">
      <PageHeader
        eyebrow="inference"
        title="Models"
        description="Choose the model that answers, or add a new one. One model runs at a time."
        actions={
          <>
            <button type="button" className={btn.ghost} onClick={() => void scan()} disabled={scanning}>
              {scanning ? <Spinner /> : <Icon name="refresh" className="h-3.5 w-3.5" />}
              Rescan
            </button>
            <button
              type="button"
              className={btn.ghost}
              onClick={() => fileRef.current?.click()}
              disabled={upload !== null}
            >
              <Icon name="upload" className="h-3.5 w-3.5" />
              Upload a file
            </button>
            <input
              ref={fileRef}
              type="file"
              accept=".gguf"
              className="hidden"
              onChange={(event) => {
                const file = event.target.files?.[0];
                if (file) void choose(file);
                event.target.value = "";
              }}
            />
          </>
        }
      />

      <Messages error={error ?? inference.actionError} notice={notice} />
      <StaleNote error={inference.error} loadedAt={inference.loadedAt} />
      {upload && <UploadProgress upload={upload} onCancel={cancel} />}

      <Card
        title={modelName && (phase === "ready" || phase === "loading") ? modelName : "No model is running"}
        subtitle={phase === "ready" ? "This model answers now." : undefined}
        action={
          <div className="flex shrink-0 items-center gap-2">
            <span role="status">
              <PhaseBadge phase={phase} />
            </span>
            {(phase === "ready" || phase === "loading") && (
              <button type="button" className={btn.danger} onClick={() => void inference.unload()}>
                {phase === "loading" ? "Stop loading" : "Stop"}
              </button>
            )}
          </div>
        }
      >
        {phase === "unknown" ? (
          inference.error ? (
            <LoadFailed message={inference.error} onRetry={inference.refresh} />
          ) : (
            <Loading label="Reading the model status…" />
          )
        ) : (
          <div className="space-y-4">
            {phase === "loading" && (
              <p className="text-[12.5px] leading-relaxed text-muted">
                Loading <span className="font-medium text-fg">{modelName}</span>. Small models take a few
                seconds, large ones up to a few minutes. You can leave this page.
              </p>
            )}
            {phase === "failed" && (
              <ErrorNote message={`The model could not be loaded: ${status?.lastError}`} />
            )}
            {phase === "off" && (
              <p className="text-[12.5px] text-muted">Press Use next to a model below, or add a new one.</p>
            )}
            {(inference.log.length > 0 || status?.pid) && (
              <details open={phase === "failed" || undefined}>
                <summary className="cursor-pointer text-[12px] text-muted hover:text-fg">Technical details</summary>
                <dl className="mt-3 grid grid-cols-3 gap-4">
                  <Metric label="Started" value={relativeTime(status?.startedAt)} />
                  <Metric label="Process ID" value={status?.pid ?? "—"} mono />
                  <Metric label="Context" value={status?.contextSize?.toLocaleString("en") ?? "—"} mono />
                </dl>
                <CodeBlock className="mt-2 max-h-52">
                  {inference.log.slice(-40).map((line, index) => (
                    <span key={index} className="block whitespace-pre-wrap [overflow-wrap:anywhere]">
                      {line}
                    </span>
                  ))}
                </CodeBlock>
              </details>
            )}
          </div>
        )}
      </Card>

      <HubPanel
        totalMemoryBytes={memory ? memory.totalMemoryMb * MB : null}
        onInstalled={() => {
          void registry.refresh();
          void inference.refresh();
        }}
      />

      <Card
        title="Your models"
        subtitle={
          memory
            ? `Smaller models answer faster. ${formatBytes(memory.availableMemoryMb * MB)} of memory is free.`
            : "Smaller models answer faster."
        }
        bodyClassName={models?.length ? "p-0" : "p-4"}
      >
        {!models ? (
          registry.error ? (
            <LoadFailed message={registry.error} onRetry={registry.refresh} />
          ) : (
            <Loading label="Loading the model list…" />
          )
        ) : models.length === 0 ? (
          <Empty
            title="No models yet"
            hint="Add one from Hugging Face above. A small model is a good start."
          />
        ) : (
          <table className="w-full">
            <thead>
              <tr>
                <th className={th}>Model</th>
                <th className={`${th} hidden sm:table-cell`}>Quantization</th>
                <th className={`${th} hidden !text-right sm:table-cell`}>Size</th>
                <th className={`${th} hidden md:table-cell`}>Last loaded</th>
                <th className={`${th} !text-right`}>State</th>
              </tr>
            </thead>
            <tbody>
              {models.map((model) => {
                const fit = memory ? memoryFit(model, memory) : null;
                const current = modelId === model.id && phase !== "failed" && phase !== "off";

                return (
                  <tr
                    key={model.id}
                    className={`transition-colors ${model.isEnabled ? "hover:bg-raised/30" : "bg-shell/40"}`}
                  >
                    <td className={td}>
                      <p
                        className={`font-medium [overflow-wrap:anywhere] ${
                          model.isEnabled ? "text-fg" : "text-muted"
                        }`}
                      >
                        {model.displayName}
                      </p>
                      <p className="mt-0.5 font-mono text-[11.5px] text-muted sm:hidden">
                        {formatBytes(model.sizeBytes)}
                        {model.quantization && ` · ${model.quantization}`}
                      </p>
                      {model.id === smallest?.id && (
                        <p className="mt-1 text-[11.5px] text-accent">Fastest choice: the smallest model</p>
                      )}
                      {model.isEnabled && !current && fit && (
                        <p className={`mt-1 text-[11.5px] ${fit.tooLarge ? "text-danger" : "text-warn"}`}>
                          {fit.text}
                        </p>
                      )}
                      {!model.isEnabled && (
                        <p className="mt-1 text-[11.5px] text-muted">
                          The file is gone from the server. Delete the entry, or put the file back and press Rescan.
                        </p>
                      )}
                    </td>
                    <td className={`${td} hidden sm:table-cell`}>
                      {model.quantization ? <Badge>{model.quantization}</Badge> : <span className="text-muted">—</span>}
                    </td>
                    <td
                      className={`${td} hidden whitespace-nowrap text-right font-mono text-[11.5px] text-muted sm:table-cell`}
                    >
                      {formatBytes(model.sizeBytes)}
                    </td>
                    <td className={`${td} hidden whitespace-nowrap text-[12px] text-muted md:table-cell`}>
                      {model.lastLoadedAt ? relativeTime(model.lastLoadedAt) : "Never"}
                    </td>
                    <td className={`${td} whitespace-nowrap text-right`}>
                      <span className="inline-flex items-center gap-1.5">
                      {!model.isEnabled ? (
                        <Badge tone="warn">File missing</Badge>
                      ) : current ? (
                        <PhaseBadge phase={phase} />
                      ) : (
                        <button
                          type="button"
                          className={model.id === smallest?.id || !smallest ? btn.primary : btn.ghost}
                          aria-label={`Use ${model.displayName}`}
                          onClick={() => (fit?.tooLarge ? setRisky(model) : load(model))}
                          disabled={busy || phase === "unknown"}
                        >
                          Use
                        </button>
                      )}
                      {!current && (
                        <button
                          type="button"
                          className={`${btn.subtle} hover:text-danger`}
                          aria-label={`Delete ${model.displayName}`}
                          title="Delete"
                          onClick={() => setRemoving(model)}
                        >
                          <Icon name="trash" className="h-3.5 w-3.5" />
                        </button>
                      )}
                      </span>
                    </td>
                  </tr>
                );
              })}
            </tbody>
          </table>
        )}
      </Card>

      {risky && (
        <ConfirmDialog
          title="Use a model that may not fit?"
          confirmLabel="Use anyway"
          tone="primary"
          onConfirm={() => load(risky)}
          onClose={() => setRisky(null)}
        >
          <p>
            <span className="font-medium text-fg">{risky.displayName}</span> is {formatBytes(risky.sizeBytes)},
            more than the memory of this server. Loading can fail or make the server very slow.
          </p>
        </ConfirmDialog>
      )}

      {removing && (
        <ConfirmDialog
          title="Delete this model?"
          confirmLabel="Delete"
          onConfirm={() => remove(removing)}
          onClose={() => setRemoving(null)}
        >
          <p>
            <span className="font-medium text-fg">{removing.displayName}</span> ({formatBytes(removing.sizeBytes)}) is
            removed from the server. Your chats stay. To use it again you have to download it again.
          </p>
        </ConfirmDialog>
      )}
    </div>
  );
}

/** The weights need about their file size in memory, plus some room for the context. */
function memoryFit(model: Model, memory: Dashboard["system"]): { text: string; tooLarge: boolean } | null {
  const need = model.sizeBytes * 1.1;
  if (need > memory.totalMemoryMb * MB) {
    return { text: "Too large: more than the memory of this server", tooLarge: true };
  }
  return need > memory.availableMemoryMb * MB
    ? { text: "Large: needs more memory than is free now, so it can be slow", tooLarge: false }
    : null;
}

function UploadProgress({ upload, onCancel }: { upload: ModelUpload; onCancel: () => void }) {
  const percent = upload.total ? Math.floor((upload.sent / upload.total) * 100) : 0;
  const saving = upload.sent >= upload.total;

  return (
    <Card title={saving ? "Saving the model" : "Uploading a model"}>
      <div className="space-y-2.5">
        <div className="flex flex-wrap items-baseline justify-between gap-x-3 gap-y-1 text-[12.5px]">
          <span className="min-w-0 font-medium text-fg [overflow-wrap:anywhere]">{upload.name}</span>
          <span className="font-mono text-[12px] text-muted">
            {formatBytes(upload.sent)} of {formatBytes(upload.total)} · {percent}%
          </span>
        </div>
        <div
          className="h-1.5 overflow-hidden rounded-full bg-raised"
          role="progressbar"
          aria-valuenow={percent}
          aria-valuemin={0}
          aria-valuemax={100}
          aria-label={`Upload of ${upload.name}`}
        >
          <div className="h-full rounded-full bg-accent transition-[width] duration-200" style={{ width: `${percent}%` }} />
        </div>
        <div className="flex flex-wrap items-center justify-between gap-2">
          <p className="text-[12px] text-muted">
            {saving
              ? "Everything is sent. The server is writing the file, which can take a minute."
              : upload.secondsLeft === null
                ? "Keep this page open until the upload ends."
                : `About ${duration(upload.secondsLeft)} left. Keep this page open.`}
          </p>
          <button type="button" className={btn.ghost} onClick={onCancel}>
            Cancel upload
          </button>
        </div>
      </div>
    </Card>
  );
}

function duration(seconds: number): string {
  if (seconds < 60) return `${seconds} s`;
  const minutes = Math.round(seconds / 60);
  return minutes < 60 ? `${minutes} min` : `${Math.floor(minutes / 60)} h ${minutes % 60} min`;
}
