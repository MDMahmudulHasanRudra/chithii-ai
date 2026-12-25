"use client";

import { useCallback, useEffect, useRef, useState } from "react";
import { api, formatBytes, relativeTime } from "@/lib/api";
import type { InferenceStatus, Model } from "@/lib/types";
import {
  Badge,
  Card,
  CodeBlock,
  Empty,
  ErrorNote,
  Icon,
  Notice,
  PageHeader,
  Spinner,
  btn,
  td,
  th,
} from "@/components/ui";

export default function ModelsPage() {
  const [models, setModels] = useState<Model[]>([]);
  const [status, setStatus] = useState<InferenceStatus | null>(null);
  const [log, setLog] = useState<string[]>([]);
  const [busy, setBusy] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const fileRef = useRef<HTMLInputElement>(null);

  const refresh = useCallback(async () => {
    try {
      const [list, health] = await Promise.all([
        api<Model[]>("/api/models"),
        api<{ status: InferenceStatus; log: string[] }>("/api/models/status"),
      ]);
      setModels(list);
      setStatus(health.status);
      setLog(health.log.slice(-14));
      setError(null);
    } catch (err) {
      setError(err instanceof Error ? err.message : "Failed to load models");
    }
  }, []);

  useEffect(() => {
    let alive = true;
    const poll = () => {
      Promise.all([
        api<Model[]>("/api/models"),
        api<{ status: InferenceStatus; log: string[] }>("/api/models/status"),
      ])
        .then(([list, health]) => {
          if (!alive) return;
          setModels(list);
          setStatus(health.status);
          setLog(health.log.slice(-14));
          setError(null);
        })
        .catch((err) => {
          if (!alive) return;
          setError(err instanceof Error ? err.message : "Failed to load models");
        });
    };
    poll();
    const timer = setInterval(poll, 4000);
    return () => {
      alive = false;
      clearInterval(timer);
    };
  }, []);

  async function run(label: string, task: () => Promise<unknown>) {
    setBusy(label);
    setError(null);
    setNotice(null);
    try {
      await task();
    } catch (err) {
      setError(err instanceof Error ? err.message : "Action failed");
    } finally {
      setBusy(null);
      await refresh();
    }
  }

  async function load(model: Model) {
    setNotice(`Loading ${model.displayName}… this can take a few seconds.`);
    await run(model.id, async () => {
      await api(`/api/models/${model.id}/load`, { method: "POST" });
      setNotice(`${model.displayName} is loaded.`);
    });
  }

  async function upload(file: File) {
    const form = new FormData();
    form.append("file", file);
    await run("import", async () => {
      await api("/api/models/import", { method: "POST", body: form, headers: {} });
      setNotice(`Imported ${file.name}.`);
    });
  }

  const running = status?.running ?? false;

  return (
    <div className="space-y-5">
      <PageHeader
        eyebrow="inference"
        title="Models"
        description="GGUF registry on disk and the llama.cpp process that serves one of them at a time."
        actions={
          <>
            <button
              className={btn.ghost}
              onClick={() => run("scan", () => api("/api/models/scan", { method: "POST" }))}
              disabled={busy !== null}
            >
              {busy === "scan" ? <Spinner /> : <Icon name="refresh" className="h-3.5 w-3.5" />}
              Rescan
            </button>
            <button
              className={btn.ghost}
              onClick={() => fileRef.current?.click()}
              disabled={busy !== null}
            >
              {busy === "import" ? <Spinner /> : <Icon name="upload" className="h-3.5 w-3.5" />}
              Import
            </button>
            <button
              className={btn.danger}
              onClick={() => run("unload", () => api("/api/models/unload", { method: "POST" }))}
              disabled={busy !== null || !running}
            >
              Unload
            </button>
            <input
              ref={fileRef}
              type="file"
              accept=".gguf"
              className="hidden"
              onChange={(e) => {
                const file = e.target.files?.[0];
                if (file) upload(file);
                e.target.value = "";
              }}
            />
          </>
        }
      />

      <ErrorNote message={error} />
      <Notice message={notice} />

      <Card
        title="Runtime"
        subtitle={
          running
            ? `Serving ${status?.modelSlug} on 127.0.0.1:${status?.port}`
            : "No model resident — chat is disabled until one is loaded"
        }
        action={
          <Badge tone={running ? "good" : "warn"} dot>
            {running ? "running" : "stopped"}
          </Badge>
        }
      >
        <div className="grid grid-cols-2 gap-4 sm:grid-cols-4">
          <RuntimeStat label="PID" value={status?.pid ?? "—"} />
          <RuntimeStat label="Port" value={status?.port ?? "—"} />
          <RuntimeStat label="Loaded" value={relativeTime(status?.startedAt)} />
          <RuntimeStat label="Registered" value={models.length} />
        </div>

        {log.length > 0 && (
          <CodeBlock className="mt-4 max-h-40">
            {log.map((line, index) => (
              <span key={index} className="block whitespace-pre-wrap text-muted/80">
                <span className="mr-2 select-none text-muted/35">{String(index + 1).padStart(2, "0")}</span>
                {line}
              </span>
            ))}
          </CodeBlock>
        )}
      </Card>

      <Card
        title="Registry"
        subtitle="Files discovered under the mounted models directory"
        action={<Badge>{models.length} GGUF</Badge>}
        bodyClassName="p-0"
      >
        {models.length === 0 ? (
          <div className="p-4">
            <Empty
              title="No GGUF files found"
              hint="Drop a .gguf into ./models on the host, then press Rescan."
            />
          </div>
        ) : (
          <div className="overflow-x-auto">
            <table className="w-full min-w-[44rem]">
              <thead>
                <tr>
                  <th className={th}>Model</th>
                  <th className={th}>Quant</th>
                  <th className={th}>Size</th>
                  <th className={th}>Last loaded</th>
                  <th className={`${th} text-right`}>State</th>
                </tr>
              </thead>
              <tbody>
                {models.map((model) => (
                  <tr key={model.id} className="transition-colors hover:bg-raised/30">
                    <td className={td}>
                      <p className="font-medium text-fg">{model.displayName}</p>
                      <p className="font-mono text-[11px] text-muted/70">{model.slug}</p>
                    </td>
                    <td className={td}>
                      <Badge>{model.quantization ?? "—"}</Badge>
                    </td>
                    <td className={`${td} font-mono text-[11.5px] text-muted`}>
                      {formatBytes(model.sizeBytes)}
                    </td>
                    <td className={`${td} text-[12px] text-muted`}>{relativeTime(model.lastLoadedAt)}</td>
                    <td className={`${td} text-right`}>
                      {model.loaded ? (
                        <Badge tone="good" dot>
                          loaded
                        </Badge>
                      ) : (
                        <button
                          className={btn.primary}
                          onClick={() => load(model)}
                          disabled={busy !== null}
                        >
                          {busy === model.id ? <Spinner /> : null} Load
                        </button>
                      )}
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </Card>

      <p className="flex items-start gap-2 text-[11.5px] leading-relaxed text-muted/70">
        <Icon name="warning" className="mt-px h-3.5 w-3.5 shrink-0" />
        Switching models stops the current process first, so the old weights leave memory before the
        new ones are mapped. Only one model is resident at a time by design.
      </p>
    </div>
  );
}

function RuntimeStat({ label, value }: { label: string; value: React.ReactNode }) {
  return (
    <div className="min-w-0">
      <p className="text-[10.5px] uppercase tracking-[0.1em] text-muted/75">{label}</p>
      <p className="mt-1 truncate font-mono text-[12px] text-fg/90">{value}</p>
    </div>
  );
}
