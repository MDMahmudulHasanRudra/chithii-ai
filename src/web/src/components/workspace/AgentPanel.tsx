"use client";

import { useEffect, useRef, useState } from "react";
import { relativeTime } from "@/lib/api";
import type { WorkspacePlanItem, WorkspaceRun, WorkspaceStep } from "@/lib/types";
import { Badge, Icon, Spinner, btn, input } from "@/components/ui";

const activeStatuses = ["Queued", "Planning", "AwaitingPlanApproval", "Running"];

export function isRunActive(status: string): boolean {
  return activeStatuses.includes(status);
}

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

function statusTone(status: WorkspaceRun["status"]): "default" | "good" | "warn" | "bad" {
  if (status === "Completed") return "good";
  if (status === "Failed") return "bad";
  if (status === "Cancelled") return "default";
  if (status === "AwaitingPlanApproval") return "warn";
  return "warn";
}

function elapsed(run: WorkspaceRun, now: number): string {
  const start = new Date(run.startedAt ?? run.createdAt).getTime();
  const end = run.completedAt ? new Date(run.completedAt).getTime() : now;
  const seconds = Math.max(0, Math.floor((end - start) / 1000));
  const minutes = Math.floor(seconds / 60);
  return `${minutes}:${String(seconds % 60).padStart(2, "0")}`;
}

export default function AgentPanel({
  run,
  steps,
  liveText,
  runs,
  modelReady,
  busy,
  error,
  onStart,
  onCancel,
  onApprove,
  onSelectRun,
  onClearRun,
}: {
  run: WorkspaceRun | null;
  steps: WorkspaceStep[];
  liveText: string;
  runs: WorkspaceRun[];
  modelReady: boolean;
  busy: boolean;
  error: string | null;
  onStart: (prompt: string, mode: "chat" | "build") => Promise<void>;
  onCancel: () => Promise<void>;
  onApprove: (files: WorkspacePlanItem[]) => Promise<void>;
  onSelectRun: (id: string) => void;
  onClearRun: () => void;
}) {
  const [prompt, setPrompt] = useState("");
  const [mode, setMode] = useState<"chat" | "build">("chat");
  const planSourceKey = `${run?.id ?? ""}:${JSON.stringify(run?.plan ?? [])}`;
  const [planDraft, setPlanDraft] = useState<{
    key: string;
    files: WorkspacePlanItem[];
    newPath: string;
  }>(() => ({ key: planSourceKey, files: run?.plan ?? [], newPath: "" }));
  const [historyOpen, setHistoryOpen] = useState(false);
  const [now, setNow] = useState(() => Date.now());
  const bottomRef = useRef<HTMLDivElement>(null);

  const planFiles = planDraft.key === planSourceKey ? planDraft.files : (run?.plan ?? []);
  const newPlanPath = planDraft.key === planSourceKey ? planDraft.newPath : "";

  function setPlanFiles(updater: (current: WorkspacePlanItem[]) => WorkspacePlanItem[]) {
    setPlanDraft((draft) => {
      const base = draft.key === planSourceKey ? draft.files : (run?.plan ?? []);
      const currentNewPath = draft.key === planSourceKey ? draft.newPath : "";
      return { key: planSourceKey, files: updater(base), newPath: currentNewPath };
    });
  }

  function setNewPlanPath(value: string) {
    setPlanDraft((draft) => {
      const base = draft.key === planSourceKey ? draft.files : (run?.plan ?? []);
      return { key: planSourceKey, files: base, newPath: value };
    });
  }

  const active = run ? isRunActive(run.status) : false;

  useEffect(() => {
    if (!active) return;
    const tick = () => setNow(Date.now());
    const immediate = setTimeout(tick, 0);
    const timer = setInterval(tick, 1_000);
    return () => {
      clearTimeout(immediate);
      clearInterval(timer);
    };
  }, [active, run?.id]);

  useEffect(() => {
    bottomRef.current?.scrollIntoView({ block: "end" });
  }, [steps.length, liveText, run?.status]);

  async function start() {
    const value = prompt.trim();
    if (!value || busy) return;
    await onStart(value, mode);
    setPrompt("");
  }

  return (
    <aside className="flex min-h-0 flex-col rounded-card border border-line bg-card">
      <header className="flex items-center justify-between gap-2 border-b border-line px-3 py-2.5">
        <div className="flex items-center gap-2">
          <Icon name="spark" className="h-3.5 w-3.5 text-accent" />
          <span className="text-[12px] font-semibold text-fg">Agent</span>
          {run && active && <Spinner className="h-3 w-3 text-accent" />}
        </div>
        <Badge tone={modelReady ? "good" : "warn"} dot>
          {modelReady ? "model ready" : "no model"}
        </Badge>
      </header>

      <div className="min-h-0 flex-1 space-y-3 overflow-y-auto p-3">
        {error && (
          <p className="flex items-start gap-2 rounded-lg border border-danger/35 bg-danger/10 px-2.5 py-2 text-[11.5px] text-danger">
            <Icon name="warning" className="mt-px h-3.5 w-3.5 shrink-0" />
            <span className="break-words">{error}</span>
          </p>
        )}

        {!run && (
          <div className="space-y-2.5">
            <p className="text-[11.5px] leading-relaxed text-muted">
              Describe what to build or change. The agent reads and writes files only — it never
              runs shell commands.
            </p>

            <textarea
              value={prompt}
              onChange={(event) => setPrompt(event.target.value)}
              onKeyDown={(event) => {
                if (event.key === "Enter" && (event.ctrlKey || event.metaKey)) void start();
              }}
              rows={4}
              placeholder="Build a todo app with plain HTML, CSS and JavaScript…"
              className={`${input} resize-none leading-relaxed`}
            />

            <div className="grid grid-cols-2 gap-1 rounded-lg border border-line bg-shell p-1">
              <button
                type="button"
                onClick={() => setMode("chat")}
                className={`rounded-md px-2 py-1.5 text-[11.5px] font-medium transition-colors ${
                  mode === "chat" ? "bg-raised text-fg" : "text-muted hover:text-fg"
                }`}
              >
                Edit / ask
              </button>
              <button
                type="button"
                onClick={() => setMode("build")}
                className={`rounded-md px-2 py-1.5 text-[11.5px] font-medium transition-colors ${
                  mode === "build" ? "bg-raised text-fg" : "text-muted hover:text-fg"
                }`}
              >
                Build project
              </button>
            </div>

            <button
              type="button"
              onClick={() => void start()}
              disabled={!prompt.trim() || busy || !modelReady}
              className={`${btn.primary} w-full`}
            >
              {busy ? <Spinner /> : <Icon name="play" className="h-3.5 w-3.5" />}
              {mode === "build" ? "Plan & build" : "Run agent"}
            </button>

            <p className="text-[10.5px] leading-relaxed text-muted/65">
              Tip: Ctrl+Enter runs. Build mode asks for a plan first, then writes files one at a time.
            </p>
          </div>
        )}

        {run && (
          <div className="space-y-2.5">
            <div className="rounded-lg border border-line bg-shell/60 p-2.5">
              <div className="flex flex-wrap items-center gap-1.5">
                <Badge tone={statusTone(run.status)} dot={active}>
                  {run.status === "AwaitingPlanApproval" ? "Awaiting approval" : run.status}
                </Badge>
                <Badge>{run.mode === "build" ? "build" : "edit"}</Badge>
                <span className="ml-auto font-mono text-[10px] text-muted">
                  {elapsed(run, now)}
                </span>
              </div>
              <p className="mt-2 line-clamp-3 text-[11.5px] leading-relaxed text-muted">
                {run.prompt}
              </p>
              {run.error && run.status !== "Completed" && (
                <p className="mt-1.5 text-[11px] text-danger">{run.error}</p>
              )}
            </div>

            {run.status === "AwaitingPlanApproval" && (
              <div className="space-y-2 rounded-lg border border-accent/35 bg-accent/[0.06] p-2.5">
                <p className="flex items-center gap-1.5 text-[11.5px] font-medium text-accent">
                  <Icon name="check" className="h-3.5 w-3.5" />
                  Review the plan
                </p>

                <div className="max-h-56 space-y-1 overflow-y-auto pr-1">
                  {planFiles.map((file, index) => (
                    <div key={`${file.path}-${index}`} className="flex items-center gap-1">
                      <input
                        value={file.path}
                        onChange={(event) =>
                          setPlanFiles((current) =>
                            current.map((item, i) =>
                              i === index ? { ...item, path: event.target.value } : item
                            )
                          )
                        }
                        className={`${input} h-7 min-w-0 flex-1 px-2 py-0.5 font-mono text-[10.5px]`}
                      />
                      <input
                        value={file.purpose}
                        onChange={(event) =>
                          setPlanFiles((current) =>
                            current.map((item, i) =>
                              i === index ? { ...item, purpose: event.target.value } : item
                            )
                          )
                        }
                        placeholder="purpose"
                        className={`${input} h-7 w-24 shrink-0 px-2 py-0.5 text-[10.5px]`}
                      />
                      <button
                        type="button"
                        aria-label={`Remove ${file.path}`}
                        onClick={() => setPlanFiles((current) => current.filter((_, i) => i !== index))}
                        className="grid h-7 w-6 shrink-0 place-items-center rounded text-muted transition-colors hover:text-danger"
                      >
                        <Icon name="close" className="h-3 w-3" />
                      </button>
                    </div>
                  ))}
                </div>

                <div className="flex gap-1">
                  <input
                    value={newPlanPath}
                    onChange={(event) => setNewPlanPath(event.target.value)}
                    onKeyDown={(event) => {
                      if (event.key !== "Enter") return;
                      const value = newPlanPath.trim();
                      if (!value) return;
                      setPlanFiles((current) => [...current, { path: value, purpose: "" }]);
                      setNewPlanPath("");
                    }}
                    placeholder="add file path"
                    className={`${input} h-7 flex-1 px-2 py-0.5 font-mono text-[10.5px]`}
                  />
                  <button
                    type="button"
                    onClick={() => {
                      const value = newPlanPath.trim();
                      if (!value) return;
                      setPlanFiles((current) => [...current, { path: value, purpose: "" }]);
                      setNewPlanPath("");
                    }}
                    className={`${btn.ghost} px-2 py-1`}
                  >
                    <Icon name="plus" className="h-3 w-3" />
                  </button>
                </div>

                <div className="flex gap-2">
                  <button
                    type="button"
                    onClick={() => void onApprove(planFiles)}
                    disabled={busy || planFiles.length === 0}
                    className={`${btn.primary} flex-1`}
                  >
                    {busy ? <Spinner /> : <Icon name="play" className="h-3.5 w-3.5" />}
                    Approve & build
                  </button>
                  <button
                    type="button"
                    onClick={() => void onCancel()}
                    disabled={busy}
                    className={btn.danger}
                  >
                    Cancel
                  </button>
                </div>
              </div>
            )}

            <div className="space-y-1">
              {steps.map((step) => {
                const visual = stepVisual[step.kind];
                return (
                  <div
                    key={step.id}
                    className="flex items-start gap-2 rounded-md px-1 py-1 text-[11px] leading-snug"
                  >
                    <Icon
                      name={visual.icon}
                      className={`mt-0.5 h-3 w-3 shrink-0 ${visual.tone}`}
                    />
                    <div className="min-w-0 flex-1">
                      <p className="break-words text-fg/85">{step.summary}</p>
                      {step.path && (
                        <p className="truncate font-mono text-[10px] text-muted/70">{step.path}</p>
                      )}
                      {step.kind === "error" && step.detail && (
                        <details className="mt-0.5">
                          <summary className="cursor-pointer text-[10px] text-muted/70">
                            details
                          </summary>
                          <pre className="mt-1 max-h-32 overflow-auto whitespace-pre-wrap rounded border border-line bg-shell p-1.5 font-mono text-[10px] text-muted">
                            {step.detail}
                          </pre>
                        </details>
                      )}
                    </div>
                  </div>
                );
              })}

              {active && liveText && (
                <div className="rounded-md border border-line/70 bg-shell/70 px-2 py-1.5">
                  <p className="mb-0.5 font-mono text-[9.5px] uppercase tracking-[0.14em] text-muted/60">
                    model output
                  </p>
                  <pre className="max-h-28 overflow-hidden whitespace-pre-wrap break-words font-mono text-[10px] leading-relaxed text-muted">
                    {liveText.slice(-900)}
                  </pre>
                </div>
              )}

              {active && !liveText && (
                <p className="flex items-center gap-1.5 px-1 py-1 text-[11px] text-muted/70">
                  <Spinner className="h-3 w-3" /> Waiting for the model…
                </p>
              )}

              <div ref={bottomRef} />
            </div>

            {active && (
              <button
                type="button"
                onClick={() => void onCancel()}
                disabled={busy}
                className={`${btn.danger} w-full justify-center`}
              >
                <Icon name="stop" className="h-3.5 w-3.5" />
                Stop run
              </button>
            )}

            {!active && (
              <button type="button" onClick={onClearRun} className={`${btn.ghost} w-full`}>
                <Icon name="plus" className="h-3.5 w-3.5" />
                Start another run
              </button>
            )}
          </div>
        )}

        {runs.length > 0 && (
          <div className="border-t border-line pt-2">
            <button
              type="button"
              onClick={() => setHistoryOpen((value) => !value)}
              className="flex w-full items-center justify-between gap-2 rounded-md px-1 py-1 text-[10.5px] font-medium uppercase tracking-[0.12em] text-muted transition-colors hover:text-fg"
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
              <div className="mt-1 space-y-1">
                {runs.slice(0, 8).map((item) => (
                  <button
                    key={item.id}
                    type="button"
                    onClick={() => onSelectRun(item.id)}
                    className={`flex w-full items-center gap-2 rounded-md px-1.5 py-1 text-left text-[11px] transition-colors hover:bg-raised ${
                      item.id === run?.id ? "bg-raised" : ""
                    }`}
                  >
                    <Badge tone={statusTone(item.status)}>{item.status}</Badge>
                    <span className="min-w-0 flex-1 truncate text-muted">{item.prompt}</span>
                    <span className="shrink-0 font-mono text-[9.5px] text-muted/60">
                      {relativeTime(item.createdAt)}
                    </span>
                  </button>
                ))}
              </div>
            )}
          </div>
        )}
      </div>
    </aside>
  );
}
