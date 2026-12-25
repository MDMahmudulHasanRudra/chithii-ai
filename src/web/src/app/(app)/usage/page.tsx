"use client";

import { useCallback, useEffect, useState } from "react";
import { api, formatDate } from "@/lib/api";
import type { UsageLog } from "@/lib/types";
import {
  Badge,
  Card,
  Empty,
  ErrorNote,
  Icon,
  Notice,
  PageHeader,
  Stat,
  btn,
  td,
  th,
} from "@/components/ui";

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
    let alive = true;
    api<UsageLog[]>("/api/usage?take=200")
      .then((list) => {
        if (!alive) return;
        setLogs(list);
        setError(null);
      })
      .catch((err) => {
        if (!alive) return;
        setError(err instanceof Error ? err.message : "Failed to load usage");
      });
    return () => {
      alive = false;
    };
  }, []);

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
      failed: acc.failed + (log.statusCode >= 400 ? 1 : 0),
    }),
    { requests: 0, tokens: 0, ms: 0, failed: 0 }
  );

  return (
    <div className="space-y-5">
      <PageHeader
        eyebrow="accounting"
        title="Usage"
        description="Per-request tokens and latency for the 200 most recent completions."
        actions={
          <>
            <button className={btn.ghost} onClick={load}>
              <Icon name="refresh" className="h-3.5 w-3.5" />
              Refresh
            </button>
            <button className={btn.danger} onClick={clear}>
              <Icon name="trash" className="h-3.5 w-3.5" />
              Clear logs
            </button>
          </>
        }
      />

      <ErrorNote message={error} />
      <Notice message={notice} />

      <div className="grid gap-3 sm:grid-cols-2 xl:grid-cols-4">
        <Stat label="Requests" value={totals.requests.toLocaleString()} icon="usage" />
        <Stat label="Tokens" value={totals.tokens.toLocaleString()} icon="spark" />
        <Stat
          label="Avg latency"
          value={`${totals.requests ? Math.round(totals.ms / totals.requests) : 0} ms`}
          icon="power"
        />
        <Stat
          label="Failures"
          value={totals.failed}
          tone={totals.failed > 0 ? "bad" : "good"}
          icon="warning"
        />
      </div>

      <Card title="Request log" subtitle="Newest first" bodyClassName="p-0">
        {logs.length === 0 ? (
          <div className="p-4">
            <Empty title="No requests recorded yet" hint="Chat or call /v1 to generate traffic." />
          </div>
        ) : (
          <div className="max-h-[32rem] overflow-auto">
            <table className="w-full min-w-[48rem]">
              <thead className="sticky top-0 z-10 bg-card">
                <tr>
                  <th className={th}>Time</th>
                  <th className={th}>Endpoint</th>
                  <th className={th}>Key</th>
                  <th className={th}>Status</th>
                  <th className={th}>In</th>
                  <th className={th}>Out</th>
                  <th className={`${th} text-right`}>Duration</th>
                </tr>
              </thead>
              <tbody>
                {logs.map((log) => (
                  <tr key={log.id} className="transition-colors hover:bg-raised/30">
                    <td className={`${td} whitespace-nowrap font-mono text-[11px] text-muted`}>
                      {formatDate(log.createdAt)}
                    </td>
                    <td className={`${td} font-mono text-[11.5px] text-fg/85`}>{log.endpoint}</td>
                    <td className={`${td} text-[12px] text-muted`}>{log.keyName ?? "admin"}</td>
                    <td className={td}>
                      <Badge tone={log.statusCode < 400 ? "good" : "bad"}>{log.statusCode}</Badge>
                    </td>
                    <td className={`${td} font-mono text-[11.5px] text-muted`}>{log.promptTokens}</td>
                    <td className={`${td} font-mono text-[11.5px] text-muted`}>
                      {log.completionTokens}
                    </td>
                    <td className={`${td} text-right font-mono text-[11.5px] text-muted`}>
                      {log.durationMs} ms
                    </td>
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
