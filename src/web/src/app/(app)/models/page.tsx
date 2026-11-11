"use client";

import { useCallback, useEffect, useRef, useState } from "react";
import { api, formatBytes, relativeTime } from "@/lib/api";
import type { InferenceStatus, Model } from "@/lib/types";
import { Badge, Card, Empty, ErrorNote, Spinner, btn } from "@/components/ui";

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
    refresh();
    const timer = setInterval(refresh, 4000);
    return () => clearInterval(timer);
  }, [refresh]);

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

  return (
    <div className="space-y-6">
      <div className="flex flex-wrap items-end justify-between gap-3">
        <div>
          <h1 className="text-lg font-semibold tracking-tight text-zinc-100">Models</h1>
          <p className="mt-0.5 text-sm text-zinc-500">GGUF registry and llama.cpp lifecycle.</p>
        </div>
        <div className="flex gap-2">
          <button className={btn.ghost} onClick={() => run("scan", () => api("/api/models/scan", { method: "POST" }))} disabled={busy !== null}>
            {busy === "scan" ? <Spinner /> : null} Rescan folder
          </button>
          <button className={btn.ghost} onClick={() => fileRef.current?.click()} disabled={busy !== null}>
            {busy === "import" ? <Spinner /> : null} Import GGUF
          </button>
          <button
            className={btn.ghost}
            onClick={() => run("unload", () => api("/api/models/unload", { method: "POST" }))}
            disabled={busy !== null || !status?.running}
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
        </div>
      </div>

      <ErrorNote message={error} />
      {notice && (
        <p className="rounded-lg border border-indigo-500/25 bg-indigo-500/10 px-3 py-2 text-xs text-indigo-200">
          {notice}
        </p>
      )}

      <Card
        title="Runtime"
        subtitle={status?.running ? `Serving ${status.modelSlug} on port ${status.port}` : "No model loaded"}
        action={status?.running ? <Badge tone="good">running</Badge> : <Badge tone="warn">stopped</Badge>}
      >
        <div className="grid gap-4 sm:grid-cols-4">
          <div>
            <p className="text-xs text-zinc-500">PID</p>
            <p className="mt-1 font-mono text-sm text-zinc-300">{status?.pid ?? "—"}</p>
          </div>
          <div>
            <p className="text-xs text-zinc-500">Port</p>
            <p className="mt-1 font-mono text-sm text-zinc-300">{status?.port ?? "—"}</p>
          </div>
          <div>
            <p className="text-xs text-zinc-500">Loaded</p>
            <p className="mt-1 text-sm text-zinc-300">{relativeTime(status?.startedAt)}</p>
          </div>
          <div>
            <p className="text-xs text-zinc-500">Models</p>
            <p className="mt-1 text-sm text-zinc-300">{models.length}</p>
          </div>
        </div>

        {log.length > 0 && (
          <pre className="mt-4 max-h-40 overflow-auto rounded-lg border border-white/[0.06] bg-black/50 p-3 font-mono text-[11px] leading-relaxed text-zinc-500">
            {log.join("\n")}
          </pre>
        )}
      </Card>

      <Card title="Registry" subtitle="Files found under the models directory" bodyClassName="p-0">
        {models.length === 0 ? (
          <div className="p-5">
            <Empty title="No GGUF files yet" hint="Drop a .gguf into the models folder and press Rescan." />
          </div>
        ) : (
          <table className="w-full text-sm">
            <thead>
              <tr className="border-b border-white/[0.06] text-left text-[11px] uppercase tracking-wider text-zinc-500">
                <th className="px-5 py-2.5 font-medium">Model</th>
                <th className="px-3 py-2.5 font-medium">Quant</th>
                <th className="px-3 py-2.5 font-medium">Size</th>
                <th className="px-3 py-2.5 font-medium">Last loaded</th>
                <th className="px-5 py-2.5 text-right font-medium">Action</th>
              </tr>
            </thead>
            <tbody>
              {models.map((model) => (
                <tr key={model.id} className="border-b border-white/[0.03] last:border-0">
                  <td className="px-5 py-3">
                    <p className="font-medium text-zinc-200">{model.displayName}</p>
                    <p className="font-mono text-[11px] text-zinc-600">{model.slug}</p>
                  </td>
                  <td className="px-3 py-3">
                    <Badge>{model.quantization ?? "—"}</Badge>
                  </td>
                  <td className="px-3 py-3 text-zinc-400">{formatBytes(model.sizeBytes)}</td>
                  <td className="px-3 py-3 text-zinc-500">{relativeTime(model.lastLoadedAt)}</td>
                  <td className="px-5 py-3 text-right">
                    {model.loaded ? (
                      <Badge tone="good">loaded</Badge>
                    ) : (
                      <button className={btn.primary} onClick={() => load(model)} disabled={busy !== null}>
                        {busy === model.id ? <Spinner /> : null} Load
                      </button>
                    )}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        )}
      </Card>
    </div>
  );
}
