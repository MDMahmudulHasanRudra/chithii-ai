"use client";

import Link from "next/link";
import { useEffect, useState } from "react";
import { api, formatBytes, relativeTime } from "@/lib/api";
import type { Dashboard } from "@/lib/types";
import { Badge, Card, Empty, ErrorNote, Stat } from "@/components/ui";

export default function DashboardPage() {
  const [data, setData] = useState<Dashboard | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    let alive = true;

    const load = () =>
      api<Dashboard>("/api/dashboard")
        .then((result) => alive && setData(result))
        .catch((err) => alive && setError(err instanceof Error ? err.message : "Failed to load"));

    load();
    const timer = setInterval(load, 5000);
    return () => {
      alive = false;
      clearInterval(timer);
    };
  }, []);

  const inference = data?.inference;

  return (
    <div className="space-y-6">
      <div>
        <h1 className="text-lg font-semibold tracking-tight text-zinc-100">Dashboard</h1>
        <p className="mt-0.5 text-sm text-zinc-500">Runtime, model and usage at a glance.</p>
      </div>

      <ErrorNote message={error} />

      {!data ? (
        <Empty title="Loading…" />
      ) : (
        <>
          <div className="grid gap-4 sm:grid-cols-2 lg:grid-cols-4">
            <Stat
              label="Inference"
              value={inference?.running ? "Running" : "Stopped"}
              tone={inference?.running ? "good" : "warn"}
              hint={inference?.modelSlug ?? "No model loaded"}
            />
            <Stat
              label="Requests"
              value={data.totals.requests.toLocaleString()}
              hint={`${data.totals.sessions} sessions · ${data.totals.messages} messages`}
            />
            <Stat
              label="Tokens"
              value={data.totals.tokens.toLocaleString()}
              hint={`${data.totals.promptTokens.toLocaleString()} in · ${data.totals.completionTokens.toLocaleString()} out`}
            />
            <Stat
              label="Models"
              value={data.models.total}
              hint={data.models.loaded ? `Loaded: ${data.models.loaded}` : "Nothing loaded"}
            />
          </div>

          <div className="grid gap-4 lg:grid-cols-2">
            <Card
              title="Inference runtime"
              subtitle="llama.cpp child process"
              action={
                <Link href="/models" className="text-xs text-indigo-400 hover:text-indigo-300">
                  Manage →
                </Link>
              }
            >
              <dl className="grid grid-cols-2 gap-4 text-sm">
                <div>
                  <dt className="text-xs text-zinc-500">Status</dt>
                  <dd className="mt-1">
                    {inference?.running ? (
                      <Badge tone="good">running</Badge>
                    ) : (
                      <Badge tone="warn">stopped</Badge>
                    )}
                  </dd>
                </div>
                <div>
                  <dt className="text-xs text-zinc-500">Model</dt>
                  <dd className="mt-1 truncate text-zinc-200">{inference?.modelSlug ?? "—"}</dd>
                </div>
                <div>
                  <dt className="text-xs text-zinc-500">Port</dt>
                  <dd className="mt-1 font-mono text-zinc-300">{inference?.port}</dd>
                </div>
                <div>
                  <dt className="text-xs text-zinc-500">Started</dt>
                  <dd className="mt-1 text-zinc-300">{relativeTime(inference?.startedAt)}</dd>
                </div>
                <div>
                  <dt className="text-xs text-zinc-500">Context</dt>
                  <dd className="mt-1 text-zinc-300">{data.settings.contextSize.toLocaleString()} tokens</dd>
                </div>
                <div>
                  <dt className="text-xs text-zinc-500">GPU layers</dt>
                  <dd className="mt-1 text-zinc-300">{data.settings.gpuLayers}</dd>
                </div>
              </dl>
            </Card>

            <Card title="Host" subtitle={data.system.os}>
              <dl className="grid grid-cols-2 gap-4 text-sm">
                <div>
                  <dt className="text-xs text-zinc-500">Memory</dt>
                  <dd className="mt-1 text-zinc-300">
                    {formatBytes(data.system.availableMemoryMb * 1024 * 1024)} free of{" "}
                    {formatBytes(data.system.totalMemoryMb * 1024 * 1024)}
                  </dd>
                </div>
                <div>
                  <dt className="text-xs text-zinc-500">Process memory</dt>
                  <dd className="mt-1 text-zinc-300">{formatBytes(data.system.processMemoryMb * 1024 * 1024)}</dd>
                </div>
                <div>
                  <dt className="text-xs text-zinc-500">CPU threads</dt>
                  <dd className="mt-1 text-zinc-300">{data.system.processorCount}</dd>
                </div>
                <div>
                  <dt className="text-xs text-zinc-500">Load 1m</dt>
                  <dd className="mt-1 text-zinc-300">
                    {data.system.loadAverage1m === null ? "—" : data.system.loadAverage1m.toFixed(2)}
                  </dd>
                </div>
              </dl>
            </Card>
          </div>

          <Card title="Recent requests" subtitle="Newest first" bodyClassName="p-0">
            {data.recent.length === 0 ? (
              <div className="p-5">
                <Empty title="No requests yet" hint="Send a message from Chat to see usage here." />
              </div>
            ) : (
              <table className="w-full text-sm">
                <thead>
                  <tr className="border-b border-white/[0.06] text-left text-[11px] uppercase tracking-wider text-zinc-500">
                    <th className="px-5 py-2.5 font-medium">Endpoint</th>
                    <th className="px-3 py-2.5 font-medium">Status</th>
                    <th className="px-3 py-2.5 font-medium">Tokens</th>
                    <th className="px-3 py-2.5 font-medium">Duration</th>
                    <th className="px-5 py-2.5 text-right font-medium">When</th>
                  </tr>
                </thead>
                <tbody>
                  {data.recent.map((row) => (
                    <tr key={row.id} className="border-b border-white/[0.03] last:border-0">
                      <td className="px-5 py-3 font-mono text-xs text-zinc-300">{row.endpoint}</td>
                      <td className="px-3 py-3">
                        <Badge tone={row.statusCode < 400 ? "good" : "bad"}>{row.statusCode}</Badge>
                      </td>
                      <td className="px-3 py-3 text-zinc-400">
                        {row.promptTokens} → {row.completionTokens}
                      </td>
                      <td className="px-3 py-3 text-zinc-400">{row.durationMs} ms</td>
                      <td className="px-5 py-3 text-right text-zinc-500">{relativeTime(row.createdAt)}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            )}
          </Card>
        </>
      )}
    </div>
  );
}
