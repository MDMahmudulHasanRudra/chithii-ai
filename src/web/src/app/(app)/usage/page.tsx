"use client";

import { useState } from "react";
import { api, formatDate } from "@/lib/api";
import type { UsageLog } from "@/lib/types";
import { ConfirmDialog } from "@/components/admin/Dialog";
import { Loading, LoadFailed, Messages } from "@/components/admin/feedback";
import { useRemote } from "@/components/admin/remote";
import { Badge, Card, Empty, Icon, PageHeader, Spinner, Stat, btn, td, th } from "@/components/ui";

const TAKE = 200;

export default function UsagePage() {
  const { data: logs, error, refresh } = useRemote<UsageLog[]>(
    `/api/usage?take=${TAKE}`,
    "Could not load the request log."
  );
  const [notice, setNotice] = useState<string | null>(null);
  const [refreshing, setRefreshing] = useState(false);
  const [confirming, setConfirming] = useState(false);

  async function reload() {
    setRefreshing(true);
    setNotice(null);
    await refresh();
    setRefreshing(false);
  }

  async function clear() {
    const result = await api<{ message: string }>("/api/usage", { method: "DELETE" });
    setNotice(result.message);
    await refresh();
  }

  return (
    <div className="space-y-5">
      <PageHeader
        eyebrow="accounting"
        title="Usage"
        description={`Tokens and time for the ${TAKE} most recent requests.`}
        actions={
          <>
            <button type="button" className={btn.ghost} onClick={() => void reload()} disabled={refreshing}>
              {refreshing ? <Spinner /> : <Icon name="refresh" className="h-3.5 w-3.5" />}
              Refresh
            </button>
            <button
              type="button"
              className={btn.danger}
              onClick={() => setConfirming(true)}
              disabled={!logs?.length}
            >
              <Icon name="trash" className="h-3.5 w-3.5" />
              Clear log
            </button>
          </>
        }
      />

      <Messages error={logs ? error : null} notice={notice} />

      {logs ? (
        <Log logs={logs} />
      ) : error ? (
        <LoadFailed message={error} onRetry={refresh} />
      ) : (
        <Loading label="Loading the request log…" />
      )}

      {confirming && (
        <ConfirmDialog
          title="Clear the whole request log?"
          confirmLabel="Clear log"
          onConfirm={clear}
          onClose={() => setConfirming(false)}
        >
          <p>
            This deletes every logged request, also those older than the {TAKE} shown here. The totals on
            the dashboard go back to zero. It cannot be undone.
          </p>
        </ConfirmDialog>
      )}
    </div>
  );
}

function Log({ logs }: { logs: UsageLog[] }) {
  const tokens = logs.reduce((sum, log) => sum + log.totalTokens, 0);
  const ms = logs.reduce((sum, log) => sum + log.durationMs, 0);
  const failed = logs.filter((log) => log.statusCode >= 400).length;

  return (
    <>
      <div className="grid grid-cols-2 gap-3 xl:grid-cols-4">
        <Stat label="Requests" value={logs.length.toLocaleString()} icon="usage" />
        <Stat label="Tokens" value={tokens.toLocaleString()} icon="spark" />
        <Stat
          label="Average time"
          value={logs.length ? `${Math.round(ms / logs.length).toLocaleString()} ms` : "—"}
          icon="power"
        />
        <Stat label="Failed" value={failed} tone={failed > 0 ? "bad" : "default"} icon="warning" />
      </div>

      <Card title="Request log" subtitle="Newest first" bodyClassName="p-0">
        {logs.length === 0 ? (
          <div className="p-4">
            <Empty title="No requests yet" hint="Chat, or call /v1 with an API key, and requests show up here." />
          </div>
        ) : (
          <div className="max-h-[32rem] overflow-auto" tabIndex={0} role="region" aria-label="Request log">
            <table className="w-full">
              <thead className="sticky top-0 z-10 bg-card">
                <tr>
                  <th className={th}>Request</th>
                  <th className={`${th} hidden md:table-cell`}>Time</th>
                  <th className={`${th} hidden sm:table-cell`}>Key</th>
                  <th className={th}>Status</th>
                  <th className={`${th} hidden !text-right sm:table-cell`}>In</th>
                  <th className={`${th} hidden !text-right sm:table-cell`}>Out</th>
                  <th className={`${th} !text-right`}>Duration</th>
                </tr>
              </thead>
              <tbody>
                {logs.map((log) => (
                  <tr key={log.id} className="transition-colors hover:bg-raised/30">
                    <td className={`${td} break-all font-mono text-[11.5px] text-fg/90`}>
                      {log.endpoint}
                      <span className="mt-0.5 block break-normal font-sans text-[11.5px] text-muted md:hidden">
                        {formatDate(log.createdAt)}
                      </span>
                      <span className="block break-normal font-sans text-[11.5px] text-muted sm:hidden">
                        {log.keyName ?? "Console"} · {log.promptTokens} in · {log.completionTokens} out
                      </span>
                    </td>
                    <td className={`${td} hidden whitespace-nowrap text-[12px] text-muted md:table-cell`}>
                      {formatDate(log.createdAt)}
                    </td>
                    <td className={`${td} hidden break-words text-[12px] text-muted sm:table-cell`}>
                      {log.keyName ?? "Console"}
                    </td>
                    <td className={td}>
                      <Badge tone={log.statusCode < 400 ? "good" : "bad"}>{log.statusCode}</Badge>
                    </td>
                    <td className={`${td} hidden text-right font-mono text-[11.5px] text-muted sm:table-cell`}>
                      {log.promptTokens.toLocaleString()}
                    </td>
                    <td className={`${td} hidden text-right font-mono text-[11.5px] text-muted sm:table-cell`}>
                      {log.completionTokens.toLocaleString()}
                    </td>
                    <td className={`${td} whitespace-nowrap text-right font-mono text-[11.5px] text-muted`}>
                      {log.durationMs.toLocaleString()} ms
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </Card>
    </>
  );
}
