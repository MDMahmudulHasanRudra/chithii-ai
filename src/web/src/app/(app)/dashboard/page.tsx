"use client";

import Link from "next/link";
import { useEffect, useState } from "react";
import { api, formatBytes, relativeTime } from "@/lib/api";
import type { Dashboard } from "@/lib/types";
import {
  Badge,
  Card,
  Empty,
  ErrorNote,
  Icon,
  PageHeader,
  Stat,
  btn,
  td,
  th,
} from "@/components/ui";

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
  const running = inference?.running ?? false;

  const memoryUsedPct = data
    ? Math.min(
        100,
        Math.max(
          0,
          Math.round(
            ((data.system.totalMemoryMb - data.system.availableMemoryMb) /
              Math.max(1, data.system.totalMemoryMb)) *
              100
          )
        )
      )
    : 0;

  return (
    <div className="space-y-5">
      <PageHeader
        eyebrow="overview"
        title="Dashboard"
        description="Live inference state, resource pressure and request accounting for this host."
        actions={
          <>
            <Link href="/models" className={btn.ghost}>
              <Icon name="models" className="h-3.5 w-3.5" />
              Manage models
            </Link>
            <Link href="/chat" className={btn.primary}>
              <Icon name="chat" className="h-3.5 w-3.5" />
              Open chat
            </Link>
          </>
        }
      />

      <ErrorNote message={error} />

      {!data ? (
        <Empty title="Loading telemetry…" hint="Polling the backend every 5 seconds." />
      ) : (
        <>
          <div className="grid gap-3 sm:grid-cols-2 xl:grid-cols-4">
            <Stat
              label="Inference"
              value={running ? "ONLINE" : "IDLE"}
              tone={running ? "good" : "warn"}
              icon="power"
              hint={inference?.modelSlug ?? "No model in memory"}
            />
            <Stat
              label="Requests"
              value={data.totals.requests.toLocaleString()}
              icon="usage"
              hint={`${data.totals.sessions} sessions · ${data.totals.messages} messages`}
            />
            <Stat
              label="Tokens"
              value={data.totals.tokens.toLocaleString()}
              icon="spark"
              hint={`${data.totals.promptTokens.toLocaleString()} in · ${data.totals.completionTokens.toLocaleString()} out`}
            />
            <Stat
              label="Models"
              value={data.models.total}
              icon="models"
              hint={data.models.loaded ? `Loaded: ${data.models.loaded}` : "Nothing loaded"}
            />
          </div>

          <div className="grid gap-3 lg:grid-cols-[1.15fr_1fr]">
            <Card
              title="Inference runtime"
              subtitle="llama-server child process inside the backend container"
              action={
                <Badge tone={running ? "good" : "warn"} dot>
                  {running ? "running" : "stopped"}
                </Badge>
              }
            >
              <dl className="grid grid-cols-2 gap-x-4 gap-y-3 sm:grid-cols-3">
                <Metric label="Model" value={inference?.modelSlug ?? "—"} mono />
                <Metric label="Port" value={inference?.port ?? "—"} mono />
                <Metric label="PID" value={inference?.pid ?? "—"} mono />
                <Metric label="Context" value={`${data.settings.contextSize.toLocaleString()} tok`} mono />
                <Metric label="GPU layers" value={data.settings.gpuLayers} mono />
                <Metric label="Started" value={relativeTime(inference?.startedAt)} />
              </dl>
            </Card>

            <Card title="Host" subtitle={data.system.os}>
              <div className="space-y-3">
                <div>
                  <div className="mb-1.5 flex items-baseline justify-between gap-2">
                    <span className="text-[11px] font-medium uppercase tracking-[0.1em] text-muted">
                      Memory
                    </span>
                    <span className="font-mono text-[11px] text-fg/80">
                      {formatBytes(data.system.availableMemoryMb * 1024 * 1024)} free ·{" "}
                      {formatBytes(data.system.totalMemoryMb * 1024 * 1024)}
                    </span>
                  </div>
                  <div
                    className="h-1.5 overflow-hidden rounded-full bg-raised"
                    role="progressbar"
                    aria-valuenow={memoryUsedPct}
                    aria-valuemin={0}
                    aria-valuemax={100}
                    aria-label="Memory used"
                  >
                    <div
                      className={`h-full rounded-full transition-[width] duration-500 ${
                        memoryUsedPct > 85 ? "bg-danger" : "bg-accent"
                      }`}
                      style={{ width: `${memoryUsedPct}%` }}
                    />
                  </div>
                </div>

                <dl className="grid grid-cols-2 gap-x-4 gap-y-3">
                  <Metric
                    label="Process RSS"
                    value={formatBytes(data.system.processMemoryMb * 1024 * 1024)}
                    mono
                  />
                  <Metric label="CPU threads" value={data.system.processorCount} mono />
                  <Metric
                    label="Load 1m"
                    value={
                      data.system.loadAverage1m === null
                        ? "—"
                        : data.system.loadAverage1m.toFixed(2)
                    }
                    mono
                  />
                  <Metric label="Uptime" value={`${data.system.uptimeHours.toFixed(1)} h`} mono />
                </dl>
              </div>
            </Card>
          </div>

          <Card
            title="Recent requests"
            subtitle="Newest first — 8 most recent"
            action={
              <Link href="/usage" className={`${btn.subtle} !px-1.5`}>
                View all
                <Icon name="arrow" className="h-3 w-3" />
              </Link>
            }
            bodyClassName="p-0"
          >
            {data.recent.length === 0 ? (
              <div className="p-4">
                <Empty title="No requests yet" hint="Send a message from Chat to populate this table." />
              </div>
            ) : (
              <div className="overflow-x-auto">
                <table className="w-full min-w-[34rem]">
                  <thead>
                    <tr>
                      <th className={th}>Endpoint</th>
                      <th className={th}>Status</th>
                      <th className={th}>Tokens in → out</th>
                      <th className={th}>Latency</th>
                      <th className={`${th} text-right`}>When</th>
                    </tr>
                  </thead>
                  <tbody>
                    {data.recent.map((row) => (
                      <tr key={row.id} className="transition-colors hover:bg-raised/30">
                        <td className={`${td} font-mono text-[11.5px] text-fg/85`}>{row.endpoint}</td>
                        <td className={td}>
                          <Badge tone={row.statusCode < 400 ? "good" : "bad"}>{row.statusCode}</Badge>
                        </td>
                        <td className={`${td} font-mono text-[11.5px] text-muted`}>
                          {row.promptTokens} → {row.completionTokens}
                        </td>
                        <td className={`${td} font-mono text-[11.5px] text-muted`}>
                          {row.durationMs} ms
                        </td>
                        <td className={`${td} text-right text-[12px] text-muted`}>
                          {relativeTime(row.createdAt)}
                        </td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            )}
          </Card>
        </>
      )}
    </div>
  );
}

function Metric({
  label,
  value,
  mono = false,
}: {
  label: string;
  value: React.ReactNode;
  mono?: boolean;
}) {
  return (
    <div className="min-w-0">
      <dt className="text-[10.5px] uppercase tracking-[0.1em] text-muted/75">{label}</dt>
      <dd
        className={`mt-1 truncate text-[12.5px] text-fg/90 ${mono ? "font-mono text-[11.5px]" : ""}`}
        title={typeof value === "string" ? value : undefined}
      >
        {value}
      </dd>
    </div>
  );
}
