"use client";

import { useCallback, useEffect, useState } from "react";
import { api, formatDate } from "@/lib/api";
import type { UsageLog } from "@/lib/types";
import { Badge, Card, Empty, ErrorNote, btn } from "@/components/ui";

export default function UsagePage() {
  const [logs, setLogs] = useState<UsageLog[]>([]);
  const [error, setError] = useState<string | null>(null);
  const [notice, setNotice] = useState<string | null>(null);

  const load = useCallback(async () => {
    try {
      setLogs(await api<UsageLog[]>("/api/usage?take=200"));
      setError(null);
    } catch (err) {
      setError(err instanceof Error ? err.message : "Failed to load usage");
    }
  }, []);

  useEffect(() => {
    load();
  }, [load]);

  async function clear() {
    if (!confirm("Delete all usage logs? This cannot be undone.")) return;
    const result = await api<{ message: string }>("/api/usage", { method: "DELETE" }).catch((err) => {
      setError(err instanceof Error ? err.message : "Failed to clear logs");
      return null;
    });
    if (result) setNotice(result.message);
    await load();
  }

  const totals = logs.reduce(
    (acc, log) => ({
      requests: acc.requests + 1,
      tokens: acc.tokens + log.totalTokens,
      ms: acc.ms + log.durationMs,
    }),
    { requests: 0, tokens: 0, ms: 0 }
  );

  return (
    <div className="space-y-6">
      <div className="flex flex-wrap items-end justify-between gap-3">
        <div>
          <h1 className="text-lg font-semibold tracking-tight text-zinc-100">Usage</h1>
          <p className="mt-0.5 text-sm text-zinc-500">Per-request accounting for the last 200 calls.</p>
        </div>
        <div className="flex gap-2">
          <button className={btn.ghost} onClick={load}>
            Refresh
          </button>
          <button className={btn.danger} onClick={clear}>
            Clear logs
          </button>
        </div>
      </div>

      <ErrorNote message={error} />
      {notice && <p className="text-xs text-emerald-300">{notice}</p>}

      <div className="grid gap-4 sm:grid-cols-3">
        <div className="rounded-2xl border border-white/[0.07] bg-[#0d0f12] px-5 py-4">
          <p className="text-[11px] uppercase tracking-wider text-zinc-500">Requests</p>
          <p className="mt-2 text-2xl font-semibold text-zinc-100">{totals.requests}</p>
        </div>
        <div className="rounded-2xl border border-white/[0.07] bg-[#0d0f12] px-5 py-4">
          <p className="text-[11px] uppercase tracking-wider text-zinc-500">Tokens</p>
          <p className="mt-2 text-2xl font-semibold text-zinc-100">{totals.tokens.toLocaleString()}</p>
        </div>
        <div className="rounded-2xl border border-white/[0.07] bg-[#0d0f12] px-5 py-4">
          <p className="text-[11px] uppercase tracking-wider text-zinc-500">Avg duration</p>
          <p className="mt-2 text-2xl font-semibold text-zinc-100">
            {totals.requests ? Math.round(totals.ms / totals.requests) : 0} ms
          </p>
        </div>
      </div>

      <Card title="Requests" bodyClassName="p-0">
        {logs.length === 0 ? (
          <div className="p-5">
            <Empty title="No requests recorded yet" />
          </div>
        ) : (
          <div className="max-h-[32rem] overflow-auto">
            <table className="w-full text-sm">
              <thead className="sticky top-0 bg-[#0d0f12]">
                <tr className="border-b border-white/[0.06] text-left text-[11px] uppercase tracking-wider text-zinc-500">
                  <th className="px-5 py-2.5 font-medium">Time</th>
                  <th className="px-3 py-2.5 font-medium">Endpoint</th>
                  <th className="px-3 py-2.5 font-medium">Key</th>
                  <th className="px-3 py-2.5 font-medium">Status</th>
                  <th className="px-3 py-2.5 font-medium">In</th>
                  <th className="px-3 py-2.5 font-medium">Out</th>
                  <th className="px-5 py-2.5 text-right font-medium">Duration</th>
                </tr>
              </thead>
              <tbody>
                {logs.map((log) => (
                  <tr key={log.id} className="border-b border-white/[0.03] last:border-0">
                    <td className="whitespace-nowrap px-5 py-2.5 text-xs text-zinc-500">{formatDate(log.createdAt)}</td>
                    <td className="px-3 py-2.5 font-mono text-xs text-zinc-300">{log.endpoint}</td>
                    <td className="px-3 py-2.5 text-xs text-zinc-500">{log.keyName ?? "admin"}</td>
                    <td className="px-3 py-2.5">
                      <Badge tone={log.statusCode < 400 ? "good" : "bad"}>{log.statusCode}</Badge>
                    </td>
                    <td className="px-3 py-2.5 text-zinc-400">{log.promptTokens}</td>
                    <td className="px-3 py-2.5 text-zinc-400">{log.completionTokens}</td>
                    <td className="px-5 py-2.5 text-right text-zinc-500">{log.durationMs} ms</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </Card>
    </div>
  );
}
