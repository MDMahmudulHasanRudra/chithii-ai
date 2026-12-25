"use client";

import { useEffect, useRef, useState } from "react";
import { relativeTime } from "@/lib/api";
import type { WorkspacePlanItem, WorkspaceRun, WorkspaceStep } from "@/lib/types";
import type { ModelPhase } from "@/components/admin/useInference";
import { Messages, PhaseBadge } from "@/components/admin/feedback";
import { Badge, Icon, Spinner, btn, input } from "@/components/ui";
import PlanEditor from "@/components/workspace/PlanEditor";
import { isRunActive } from "@/components/workspace/useAgentRun";

const stepVisual: Record<
  WorkspaceStep["kind"],
  { icon: "code" | "arrow" | "file" | "check" | "warning" | "spark"; tone: string }
> = {
  action: { icon: "code", tone: "text-accent" },
  observation: { icon: "arrow", tone: "text-muted" },
  file: { icon: "file", tone: "text-accent" },
  plan: { icon: "check", tone: "text-accent" },
  error: { icon: "warning", tone: "text-danger" },
  note: { icon: "spark", tone: "text-muted" },
};

const statusVisual: Record<
  WorkspaceRun["status"],
  { label: string; tone: "default" | "good" | "warn" | "bad" }
> = {
  Queued: { label: "Waiting to start", tone: "warn" },
  Planning: { label: "Planning", tone: "warn" },
  AwaitingPlanApproval: { label: "Waiting for you", tone: "warn" },
  Running: { label: "Running", tone: "warn" },
  Completed: { label: "Done", tone: "good" },
  Failed: { label: "Failed", tone: "bad" },
  Cancelled: { label: "Stopped", tone: "default" },
};

const modes = [
  { value: "chat", label: "Edit or ask" },
  { value: "build", label: "Build a project" },
] as const;

function elapsed(run: WorkspaceRun, now: number): string {
  const start = new Date(run.startedAt ?? run.createdAt).getTime();
  const end = run.completedAt ? new Date(run.completedAt).getTime() : now;
  const seconds = Math.max(0, Math.floor((end - start) / 1000));
  const minutes = Math.floor(seconds / 60);
  return `${minutes}:${String(seconds % 60).padStart(2, "0")}`;
}

export default function AgentPanel({
  className,
  run,
  steps,
  liveText,
  runs,
  modelPhase,
  canStart,
  starting,
  stopping,
  approving,
  reconnecting,
  error,
  onStart,
  onStop,
  onApprove,
  onSelectRun,
  onClearRun,
}: {
  className: string;
  run: WorkspaceRun | null;
  steps: WorkspaceStep[];
  liveText: string;
  runs: WorkspaceRun[];
  modelPhase: ModelPhase;
  /** False while the project, the model or the context size does not allow a run. */
  canStart: boolean;
  starting: boolean;
  stopping: boolean;
  approving: boolean;
  reconnecting: boolean;
  error: string | null;
  onStart: (prompt: string, mode: WorkspaceRun["mode"]) => void;
  onStop: () => void;
  onApprove: (files: WorkspacePlanItem[]) => void;
  onSelectRun: (id: string) => void;
  onClearRun: () => void;
}) {
  const [prompt, setPrompt] = useState("");
  const [mode, setMode] = useState<WorkspaceRun["mode"]>("chat");
  const [historyOpen, setHistoryOpen] = useState(false);
  const [now, setNow] = useState(() => Date.now());
  const scrollRef = useRef<HTMLDivElement>(null);
  const followRef = useRef(true);

  const active = run ? isRunActive(run.status) : false;
  const awaitingPlan = run?.status === "AwaitingPlanApproval";
  const ready = canStart && !starting && prompt.trim() !== "";

  useEffect(() => {
    if (!active) return;
    const timer = setInterval(() => setNow(Date.now()), 1_000);
    return () => clearInterval(timer);
  }, [active]);

  // Follow new output, but leave the panel alone after the user scrolled up to read.
  useEffect(() => {
    const box = scrollRef.current;
    if (box && active && !awaitingPlan && followRef.current) box.scrollTop = box.scrollHeight;
  }, [steps.length, liveText, active, awaitingPlan]);

  function start() {
    if (ready) onStart(prompt.trim(), mode);
  }

  // The request is on its way once a run is shown; until then the text stays, so a refusal loses nothing.
  const [shownRun, setShownRun] = useState(run?.id);
  if (run?.id !== shownRun) {
    setShownRun(run?.id);
    if (run && run.prompt === prompt.trim()) setPrompt("");
  }

  return (
    <aside
      aria-label="Agent"
      className={`min-h-0 flex-col overflow-hidden rounded-card border border-line bg-card ${className}`}
    >
      <header className="flex items-center justify-between gap-2 border-b border-line px-3 py-2.5">
        <h2 className="flex items-center gap-2 text-[12.5px] font-semibold text-fg">
          <Icon name="spark" className="h-3.5 w-3.5 text-accent" />
          Agent
        </h2>
        <span className="flex items-center gap-1.5 text-[11.5px] text-muted">
          Model <PhaseBadge phase={modelPhase} />
        </span>
      </header>

      <div
        ref={scrollRef}
        onScroll={(event) => {
          const box = event.currentTarget;
          followRef.current = box.scrollHeight - box.scrollTop - box.clientHeight < 60;
        }}
        className="min-h-0 flex-1 space-y-3 overflow-y-auto p-3"
      >
        <Messages error={error} />

        {!run && (
          <form
            className="space-y-3"
            onSubmit={(event) => {
              event.preventDefault();
              start();
            }}
          >
            <label className="block">
              <span className="mb-1.5 block text-[12px] leading-relaxed text-muted">
                Describe what to build or change. The agent reads and writes files; it never runs commands.
              </span>
              <textarea
                value={prompt}
                onChange={(event) => setPrompt(event.target.value)}
                onKeyDown={(event) => {
                  if (event.key !== "Enter" || !(event.ctrlKey || event.metaKey)) return;
                  event.preventDefault();
                  start();
                }}
                rows={5}
                placeholder="Build a todo app with plain HTML, CSS and JavaScript…"
                className={`${input} resize-y leading-relaxed`}
              />
            </label>

            <div
              role="group"
              aria-label="Kind of task"
              className="grid grid-cols-2 gap-1 rounded-lg border border-line bg-shell p-1"
            >
              {modes.map((item) => (
                <button
                  key={item.value}
                  type="button"
                  aria-pressed={mode === item.value}
                  onClick={() => setMode(item.value)}
                  className={`rounded-md px-2 py-1.5 text-[12px] font-medium transition-colors ${
                    mode === item.value ? "bg-raised text-fg" : "text-muted hover:text-fg"
                  }`}
                >
                  {item.label}
                </button>
              ))}
            </div>

            <button type="submit" disabled={!ready} className={`${btn.primary} w-full`}>
              {starting ? <Spinner /> : <Icon name="play" className="h-3.5 w-3.5" />}
              {mode === "build" ? "Make a plan" : "Run agent"}
            </button>

            <p className="text-[11.5px] leading-relaxed text-muted">
              {mode === "build"
                ? "You check the list of files first. Then the agent writes them one by one."
                : "The agent works on the saved files of this project. Ctrl+Enter also starts it."}
            </p>
          </form>
        )}

        {run && (
          <div className="space-y-3">
            <div className="rounded-lg border border-line bg-shell/60 p-2.5">
              <div className="flex flex-wrap items-center gap-1.5">
                <span role="status" className="inline-flex">
                  <Badge tone={statusVisual[run.status].tone} dot={active}>
                    {stopping ? "Stopping" : statusVisual[run.status].label}
                  </Badge>
                </span>
                <Badge>{run.mode === "build" ? "Build" : "Edit"}</Badge>
                <span className="ml-auto font-mono text-[11px] text-muted">{elapsed(run, now)}</span>
              </div>
              <p className="mt-2 line-clamp-3 text-[12px] leading-relaxed text-muted [overflow-wrap:anywhere]">
                {run.prompt}
              </p>
              {run.error && run.status !== "Completed" && (
                <p
                  className={`mt-1.5 text-[12px] [overflow-wrap:anywhere] ${
                    run.status === "Failed" ? "text-danger" : "text-muted"
                  }`}
                >
                  {run.error}
                </p>
              )}
            </div>

            <p
              role="status"
              className={
                reconnecting
                  ? "flex items-center gap-2 rounded-lg border border-warn/30 bg-warn/[0.08] px-2.5 py-2 text-[12px] text-warn"
                  : "sr-only"
              }
            >
              {reconnecting && (
                <>
                  <Spinner className="h-3 w-3 shrink-0" />
                  Connection lost. The run goes on; connecting again.
                </>
              )}
            </p>

            {steps.length > 0 && (
              <ol className="space-y-1" role="log" aria-label="Steps of this run">
                {steps.map((step) => (
                  <Step key={step.id} step={step} />
                ))}
              </ol>
            )}

            {awaitingPlan && run.plan && (
              <PlanEditor
                key={run.id}
                plan={run.plan}
                approving={approving}
                stopping={stopping}
                onApprove={onApprove}
                onDiscard={onStop}
              />
            )}

            {active && !awaitingPlan && liveText && (
              <div className="rounded-md border border-line bg-shell/70 px-2 py-1.5">
                <p className="mb-0.5 text-[11px] text-muted">The model is writing</p>
                <pre className="max-h-28 overflow-hidden whitespace-pre-wrap break-words font-mono text-[11px] leading-relaxed text-muted">
                  {liveText.slice(-900)}
                </pre>
              </div>
            )}

            {active && !awaitingPlan && !liveText && !reconnecting && (
              <p className="flex items-center gap-1.5 px-1 py-1 text-[12px] text-muted">
                <Spinner className="h-3 w-3" />
                {run.status === "Queued" ? "Waiting to start…" : "Waiting for the model…"}
              </p>
            )}

            {active && !awaitingPlan && (
              <button type="button" onClick={onStop} disabled={stopping} className={`${btn.danger} w-full`}>
                {stopping ? <Spinner /> : <Icon name="stop" className="h-3.5 w-3.5" />}
                {stopping ? "Stopping…" : "Stop run"}
              </button>
            )}

            {!active && (
              <button type="button" onClick={onClearRun} className={`${btn.ghost} w-full`}>
                <Icon name="plus" className="h-3.5 w-3.5" />
                New task
              </button>
            )}
          </div>
        )}

        {runs.length > 0 && (
          <div className="border-t border-line pt-2">
            <button
              type="button"
              aria-expanded={historyOpen}
              onClick={() => setHistoryOpen((value) => !value)}
              className="flex w-full items-center justify-between gap-2 rounded-md px-1 py-1.5 text-[11px] font-medium uppercase tracking-[0.1em] text-muted transition-colors hover:text-fg"
            >
              <span className="flex items-center gap-1.5">
                <Icon name="history" className="h-3 w-3" />
                History · {runs.length}
              </span>
              <Icon
                name="chevron"
                className={`h-3 w-3 transition-transform ${historyOpen ? "rotate-90" : ""}`}
              />
            </button>

            {historyOpen && (
              <ul className="mt-1 space-y-1">
                {runs.map((item) => (
                  <li key={item.id}>
                    <button
                      type="button"
                      onClick={() => onSelectRun(item.id)}
                      aria-current={item.id === run?.id ? "true" : undefined}
                      title={item.prompt}
                      className={`flex w-full items-center gap-2 rounded-md px-1.5 py-1.5 text-left text-[12px] transition-colors hover:bg-raised ${
                        item.id === run?.id ? "bg-raised" : ""
                      }`}
                    >
                      <Badge tone={statusVisual[item.status].tone}>{statusVisual[item.status].label}</Badge>
                      <span className="min-w-0 flex-1 truncate text-fg/90">{item.prompt}</span>
                      <span className="shrink-0 font-mono text-[11px] text-muted">
                        {relativeTime(item.createdAt)}
                      </span>
                    </button>
                  </li>
                ))}
              </ul>
            )}
          </div>
        )}
      </div>
    </aside>
  );
}

function Step({ step }: { step: WorkspaceStep }) {
  const visual = stepVisual[step.kind] ?? stepVisual.note;
  return (
    <li className="flex items-start gap-2 px-1 py-1 text-[12px] leading-snug">
      <Icon name={visual.icon} className={`mt-0.5 h-3 w-3 shrink-0 ${visual.tone}`} />
      <div className="min-w-0 flex-1">
        <p className="line-clamp-6 text-fg/90 [overflow-wrap:anywhere]">
          {step.kind === "error" && <span className="sr-only">Problem: </span>}
          {step.summary}
        </p>
        {step.path && <p className="truncate font-mono text-[11px] text-muted">{step.path}</p>}
        {step.kind === "error" && step.detail && (
          <details className="mt-0.5">
            <summary className="cursor-pointer text-[11.5px] text-muted">Details</summary>
            <pre className="mt-1 max-h-32 overflow-auto whitespace-pre-wrap rounded border border-line bg-shell p-1.5 font-mono text-[11px] text-muted">
              {step.detail}
            </pre>
          </details>
        )}
      </div>
    </li>
  );
}
