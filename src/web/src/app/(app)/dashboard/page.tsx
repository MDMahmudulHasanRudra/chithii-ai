"use client";

import Link from "next/link";
import { formatBytes, relativeTime } from "@/lib/api";
import type { Dashboard } from "@/lib/types";
import {
  Loading,
  LoadFailed,
  Metric,
  PhaseBadge,
  StaleNote,
  phaseTone,
} from "@/components/admin/feedback";
import { useRemote } from "@/components/admin/remote";
import { phaseOf } from "@/components/admin/useInference";
import { Badge, Card, Empty, ErrorNote, Icon, PageHeader, Stat, btn, td, th } from "@/components/ui";

const MB = 1024 * 1024;

export default function DashboardPage() {
  const { data, error, loadedAt, refresh } = useRemote<Dashboard>(
    "/api/dashboard",
    "Could not load the dashboard.",
    5_000
  );

  return (
    <div className="space-y-5">
      <PageHeader
        eyebrow="overview"
        title="Dashboard"
        description="The model, this computer and the requests it has answered."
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

      <StaleNote error={error} loadedAt={loadedAt} />

      {data ? (
        <Overview data={data} />
      ) : error ? (
        <LoadFailed message={error} onRetry={refresh} />
      ) : (
        <Loading label="Loading the dashboard…" />
      )}
    </div>
  );
}

function Overview({ data }: { data: Dashboard }) {
  const { inference, system, totals, settings } = data;
  const phase = phaseOf(inference);
  const state = phaseTone(phase);
  const memoryUsedPct = Math.min(
    100,
    Math.max(
      0,
      Math.round(
        ((system.totalMemoryMb - system.availableMemoryMb) / Math.max(1, system.totalMemoryMb)) * 100
      )
    )
  );

  return (
    <>
      <div className="grid gap-3 sm:grid-cols-2 xl:grid-cols-4">
        <Stat
          label="Model"
          value={state.label}
          tone={state.tone}
          icon="power"
          hint={inference.modelSlug ?? "Load one on the Models page"}
        />
        <Stat
          label="Requests"
          value={totals.requests.toLocaleString()}
          icon="usage"
          hint={`${totals.sessions.toLocaleString()} chats · ${totals.messages.toLocaleString()} messages`}
        />
        <Stat
          label="Tokens"
          value={totals.tokens.toLocaleString()}
          icon="spark"
          hint={`${totals.promptTokens.toLocaleString()} in · ${totals.completionTokens.toLocaleString()} out`}
        />
        <Stat
          label="Models"
          value={data.models.total}
          icon="models"
          hint={`${data.apiKeys.active} active API ${data.apiKeys.active === 1 ? "key" : "keys"}`}
        />
      </div>

      <div className="grid gap-3 lg:grid-cols-[1.15fr_1fr]">
        <Card
          title="Model server"
          subtitle="The llama.cpp process that answers requests"
          action={
            <span role="status">
              <PhaseBadge phase={phase} />
            </span>
          }
        >
          <div className="space-y-4">
            {phase === "failed" && (
              <ErrorNote message={`The last load failed: ${inference.lastError}`} />
            )}
            {(phase === "off" || phase === "failed") && (
              <p className="text-[12.5px] text-muted">
                Chat needs a model.{" "}
                <Link href="/models" className="font-medium text-accent underline underline-offset-2">
                  Load one
                </Link>
              </p>
            )}
            <dl className="grid grid-cols-2 gap-x-4 gap-y-3 sm:grid-cols-3">
              <Metric label="Model" value={inference.modelSlug ?? "—"} mono />
              <Metric label="Started" value={relativeTime(inference.startedAt)} />
              <Metric label="Process ID" value={inference.pid ?? "—"} mono />
              <Metric label="Context size" value={`${settings.contextSize.toLocaleString()} tokens`} mono />
              <Metric label="GPU layers" value={settings.gpuLayers} mono />
              <Metric label="Port" value={inference.port} mono />
            </dl>
          </div>
        </Card>

        <Card title="Host" subtitle={system.os}>
          <div className="space-y-4">
            <div>
              <div className="mb-1.5 flex flex-wrap items-baseline justify-between gap-x-2">
                <span className="text-[11px] uppercase tracking-[0.08em] text-muted">Memory</span>
                <span className="font-mono text-[12px] text-fg/90">
                  {formatBytes(system.availableMemoryMb * MB)} free of {formatBytes(system.totalMemoryMb * MB)}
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
              <Metric label="API memory" value={formatBytes(system.processMemoryMb * MB)} mono />
              <Metric label="CPU threads" value={system.processorCount} mono />
              <Metric
                label="Load, 1 minute"
                value={system.loadAverage1m === null ? "—" : system.loadAverage1m.toFixed(2)}
                mono
              />
              <Metric label="API uptime" value={`${system.uptimeHours.toFixed(1)} h`} mono />
            </dl>
          </div>
        </Card>
      </div>

      <Card
        title="Recent requests"
        subtitle="The latest 8, newest first"
        action={
          <Link href="/usage" className={`${btn.subtle} shrink-0`}>
            View all
            <Icon name="arrow" className="h-3 w-3" />
          </Link>
        }
        bodyClassName="p-0"
      >
        {data.recent.length === 0 ? (
          <div className="p-4">
            <Empty title="No requests yet" hint="Send a message in Chat and it shows up here." />
          </div>
        ) : (
          <table className="w-full">
            <thead>
              <tr>
                <th className={th}>Endpoint</th>
                <th className={th}>Status</th>
                <th className={`${th} hidden !text-right sm:table-cell`}>Tokens in</th>
                <th className={`${th} hidden !text-right sm:table-cell`}>Tokens out</th>
                <th className={`${th} hidden !text-right sm:table-cell`}>Time taken</th>
                <th className={`${th} !text-right`}>When</th>
              </tr>
            </thead>
            <tbody>
              {data.recent.map((row) => (
                <tr key={row.id} className="transition-colors hover:bg-raised/30">
                  <td className={`${td} break-all font-mono text-[11.5px] text-fg/90`}>
                    {row.endpoint}
                    <span className="mt-0.5 block break-normal text-[11px] text-muted sm:hidden">
                      {row.promptTokens} in · {row.completionTokens} out · {row.durationMs.toLocaleString()} ms
                    </span>
                  </td>
                  <td className={td}>
                    <Badge tone={row.statusCode < 400 ? "good" : "bad"}>{row.statusCode}</Badge>
                  </td>
                  <td className={`${td} hidden text-right font-mono text-[11.5px] text-muted sm:table-cell`}>
                    {row.promptTokens.toLocaleString()}
                  </td>
                  <td className={`${td} hidden text-right font-mono text-[11.5px] text-muted sm:table-cell`}>
                    {row.completionTokens.toLocaleString()}
                  </td>
                  <td className={`${td} hidden text-right font-mono text-[11.5px] text-muted sm:table-cell`}>
                    {row.durationMs.toLocaleString()} ms
                  </td>
                  <td className={`${td} whitespace-nowrap text-right text-[12px] text-muted`}>
                    {relativeTime(row.createdAt)}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        )}
      </Card>
    </>
  );
}
