"use client";

import Link from "next/link";
import { useCallback, useEffect, useRef, useState } from "react";
import { API_BASE, api } from "@/lib/api";
import type {
  AppSettings,
  InferenceStatus,
  WorkspaceChange,
  WorkspaceEntry,
  WorkspaceFileContent,
  WorkspacePlanItem,
  WorkspaceRootInfo,
  WorkspaceRun,
  WorkspaceStep,
} from "@/lib/types";
import { Badge, Empty, ErrorNote, Icon, Notice, PageHeader, Spinner, btn } from "@/components/ui";
import AgentPanel, { isRunActive } from "@/components/workspace/AgentPanel";
import ChangeLog from "@/components/workspace/ChangeLog";
import CodeEditor from "@/components/workspace/CodeEditor";
import FileTree from "@/components/workspace/FileTree";
import FolderPicker from "@/components/workspace/FolderPicker";

type Tab = {
  path: string;
  content: string;
  saved: string;
  hash: string;
  truncated: boolean;
};

type StreamPayload = {
  run?: WorkspaceRun;
  steps?: WorkspaceStep[];
  status?: string;
  error?: string | null;
  files?: WorkspacePlanItem[];
  path?: string;
  promptTokens?: number;
  completionTokens?: number;
};

type StreamEvent = {
  type: "snapshot" | "delta" | "step" | "state" | "plan" | "file" | "done";
  text?: string;
  payload?: StreamPayload;
};

export default function WorkspacePage() {
  const [root, setRoot] = useState<WorkspaceRootInfo | null>(null);
  const [project, setProject] = useState<string | null>(null);
  const [tree, setTree] = useState<Record<string, WorkspaceEntry[]>>({});
  const [expanded, setExpanded] = useState<Set<string>>(new Set());
  const [tabs, setTabs] = useState<Tab[]>([]);
  const [activePath, setActivePath] = useState<string | null>(null);
  const [changes, setChanges] = useState<WorkspaceChange[]>([]);
  const [run, setRun] = useState<WorkspaceRun | null>(null);
  const [steps, setSteps] = useState<WorkspaceStep[]>([]);
  const [liveText, setLiveText] = useState("");
  const [runs, setRuns] = useState<WorkspaceRun[]>([]);
  const [inference, setInference] = useState<InferenceStatus | null>(null);
  const [settings, setSettings] = useState<AppSettings | null>(null);
  const [busy, setBusy] = useState(false);
  const [saving, setSaving] = useState(false);
  const [undoing, setUndoing] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const [pickerOpen, setPickerOpen] = useState(false);
  const [changesOpen, setChangesOpen] = useState(true);
  const [treeLoading, setTreeLoading] = useState<Set<string>>(new Set());

  const abortRef = useRef<AbortController | null>(null);
  const projectRef = useRef<string | null>(null);
  const tabsRef = useRef<Tab[]>([]);
  const activePathRef = useRef<string | null>(null);
  const expandedRef = useRef<Set<string>>(new Set());

  useEffect(() => {
    projectRef.current = project;
    tabsRef.current = tabs;
    activePathRef.current = activePath;
    expandedRef.current = expanded;
  }, [project, tabs, activePath, expanded]);

  const loadTree = useCallback(async (path: string) => {
    setTreeLoading((current) => new Set(current).add(path));
    try {
      const entries = await api<WorkspaceEntry[]>(
        `/api/workspace/tree?path=${encodeURIComponent(path)}`
      );
      setTree((current) => ({ ...current, [path]: entries }));
    } finally {
      setTreeLoading((current) => {
        const next = new Set(current);
        next.delete(path);
        return next;
      });
    }
  }, []);

  const loadChanges = useCallback(async (projectPath: string) => {
    const list = await api<WorkspaceChange[]>(
      `/api/workspace/changes?path=${encodeURIComponent(projectPath)}`
    );
    setChanges(list);
  }, []);

  const loadRuns = useCallback(async (projectPath: string) => {
    const list = await api<WorkspaceRun[]>(
      `/api/workspace/runs?projectPath=${encodeURIComponent(projectPath)}`
    );
    setRuns(list);
    return list;
  }, []);

  const readFile = useCallback(
    async (path: string) =>
      api<WorkspaceFileContent>(`/api/workspace/file?path=${encodeURIComponent(path)}`),
    []
  );

  const refreshTree = useCallback(
    async (projectPath: string) => {
      const directories = new Set<string>([projectPath, ...Array.from(expandedRef.current)]);
      await Promise.all(
        Array.from(directories).map((directory) =>
          loadTree(directory).catch(() => undefined)
        )
      );
    },
    [loadTree]
  );

  const reloadCleanTabs = useCallback(async () => {
    const clean = tabsRef.current.filter((tab) => tab.content === tab.saved);
    await Promise.all(
      clean.map(async (tab) => {
        try {
          const file = await readFile(tab.path);
          setTabs((current) =>
            current.map((item) =>
              item.path === tab.path && item.content === item.saved
                ? {
                    ...item,
                    content: file.content,
                    saved: file.content,
                    hash: file.hash,
                    truncated: file.truncated,
                  }
                : item
            )
          );
        } catch {
          // File may have been deleted; the tree refresh will reflect that.
        }
      })
    );
  }, [readFile]);

  const subscribe = useCallback(
    (runId: string) => {
      abortRef.current?.abort();
      const controller = new AbortController();
      abortRef.current = controller;
      setLiveText("");

      void (async () => {
        try {
          const response = await fetch(`${API_BASE}/api/workspace/runs/${runId}/events`, {
            credentials: "include",
            signal: controller.signal,
          });

          if (!response.ok || !response.body) {
            const body = await response.json().catch(() => null);
            throw new Error(body?.message ?? `Stream failed (${response.status})`);
          }

          const reader = response.body.getReader();
          const decoder = new TextDecoder();
          let buffer = "";

          const handle = (raw: string) => {
            const line = raw.split("\n").find((value) => value.startsWith("data: "));
            if (!line) return;

            let event: StreamEvent;
            try {
              event = JSON.parse(line.slice(6)) as StreamEvent;
            } catch {
              return;
            }

            const payload = event.payload;

            if (event.type === "snapshot" && payload?.run) {
              setRun(payload.run);
              setSteps(payload.steps ?? []);
              setLiveText("");
              return;
            }

            if (event.type === "delta" && event.text) {
              setLiveText((current) => (current + event.text).slice(-4_000));
              return;
            }

            if (event.type === "step" && payload) {
              const step = payload as unknown as WorkspaceStep;
              setSteps((current) =>
                current.some((item) => item.id === step.id)
                  ? current
                  : [...current, step].sort((a, b) => a.index - b.index)
              );
              return;
            }

            if (event.type === "state" && payload) {
              setRun((current) =>
                current
                  ? {
                      ...current,
                      status: (payload.status as WorkspaceRun["status"]) ?? current.status,
                      error: payload.error ?? current.error,
                      promptTokens: payload.promptTokens ?? current.promptTokens,
                      completionTokens: payload.completionTokens ?? current.completionTokens,
                    }
                  : current
              );
              return;
            }

            if (event.type === "plan" && payload?.files) {
              setRun((current) => (current ? { ...current, plan: payload.files ?? null } : current));
              return;
            }

            if (event.type === "file") {
              const projectPath = projectRef.current;
              if (!projectPath) return;

              void refreshTree(projectPath);
              void loadChanges(projectPath);

              const relative = payload?.path;
              if (!relative) return;
              const workspacePath = `${projectPath}/${relative}`;
              const tab = tabsRef.current.find((item) => item.path === workspacePath);
              if (!tab || tab.content !== tab.saved) return;

              void readFile(workspacePath)
                .then((file) => {
                  setTabs((current) =>
                    current.map((item) =>
                      item.path === workspacePath && item.content === item.saved
                        ? { ...item, content: file.content, saved: file.content, hash: file.hash }
                        : item
                    )
                  );
                })
                .catch(() => undefined);
              return;
            }

            if (event.type === "done") {
              setLiveText("");
              const projectPath = projectRef.current;
              if (projectPath) {
                void refreshTree(projectPath).catch(() => undefined);
                void loadChanges(projectPath).catch(() => undefined);
                void loadRuns(projectPath).catch(() => undefined);
              }
            }
          };

          while (true) {
            const { done, value } = await reader.read();
            if (done) break;

            buffer += decoder.decode(value, { stream: true });
            const parts = buffer.split("\n\n");
            buffer = parts.pop() ?? "";
            parts.forEach(handle);
          }

          if (buffer.trim()) handle(buffer);

          if (!controller.signal.aborted) {
            const data = await api<{ run: WorkspaceRun; steps: WorkspaceStep[] }>(
              `/api/workspace/runs/${runId}`
            );
            setRun(data.run);
            setSteps(data.steps);
          }
        } catch (err) {
          if (controller.signal.aborted) return;
          setError(err instanceof Error ? err.message : "Lost the run stream.");
        }
      })();
    },
    [refreshTree, loadChanges, loadRuns, readFile]
  );

  const attachRun = useCallback(
    async (runId: string) => {
      const data = await api<{ run: WorkspaceRun; steps: WorkspaceStep[] }>(
        `/api/workspace/runs/${runId}`
      );
      setRun(data.run);
      setSteps(data.steps);
      if (isRunActive(data.run.status)) subscribe(runId);
      else setLiveText("");
    },
    [subscribe]
  );

  const openProject = useCallback(
    async (projectPath: string) => {
      abortRef.current?.abort();
      setError(null);
      setNotice(null);
      setProject(projectPath);
      projectRef.current = projectPath;
      localStorage.setItem("rudra.workspace.project", projectPath);

      setTabs([]);
      setActivePath(null);
      setRun(null);
      setSteps([]);
      setLiveText("");
      setChanges([]);
      setTree({});
      const nextExpanded = new Set([projectPath]);
      setExpanded(nextExpanded);
      expandedRef.current = nextExpanded;

      try {
        await Promise.all([loadTree(projectPath), loadChanges(projectPath)]);
        const list = await loadRuns(projectPath);
        const active = list.find((item) => isRunActive(item.status));
        if (active) await attachRun(active.id);
      } catch (err) {
        setError(err instanceof Error ? err.message : "Could not open the project.");
      }
    },
    [loadTree, loadChanges, loadRuns, attachRun]
  );

  useEffect(() => {
    let alive = true;

    void (async () => {
      try {
        const info = await api<WorkspaceRootInfo>("/api/workspace/root");
        if (!alive) return;
        setRoot(info);

        const saved = localStorage.getItem("rudra.workspace.project");
        if (saved) await openProject(saved);
        else setPickerOpen(true);
      } catch (err) {
        if (alive) setError(err instanceof Error ? err.message : "Could not load the workspace.");
      }
    })();

    return () => {
      alive = false;
    };
  }, [openProject]);

  useEffect(() => {
    let alive = true;

    const load = () =>
      api<{ status: InferenceStatus }>("/api/models/status")
        .then((result) => alive && setInference(result.status))
        .catch(() => undefined);

    load();
    const timer = setInterval(load, 10_000);

    api<AppSettings>("/api/settings")
      .then((value) => alive && setSettings(value))
      .catch(() => undefined);

    return () => {
      alive = false;
      clearInterval(timer);
    };
  }, []);

  useEffect(() => {
    if (!notice) return;
    const timer = setTimeout(() => setNotice(null), 5_000);
    return () => clearTimeout(timer);
  }, [notice]);

  useEffect(() => {
    const handler = (event: BeforeUnloadEvent) => {
      if (tabsRef.current.some((tab) => tab.content !== tab.saved)) {
        event.preventDefault();
        event.returnValue = "";
      }
    };

    window.addEventListener("beforeunload", handler);
    return () => window.removeEventListener("beforeunload", handler);
  }, []);

  useEffect(() => () => abortRef.current?.abort(), []);

  const saveActive = useCallback(async () => {
    const tab = tabsRef.current.find((item) => item.path === activePathRef.current);
    const projectPath = projectRef.current;
    if (!tab || tab.content === tab.saved || !projectPath) return;

    setSaving(true);
    setError(null);
    try {
      const change = await api<WorkspaceChange>("/api/workspace/file", {
        method: "PUT",
        json: {
          path: tab.path,
          content: tab.content,
          expectedHash: tab.hash,
          projectPath,
        },
      });

      setTabs((current) =>
        current.map((item) =>
          item.path === tab.path
            ? { ...item, saved: tab.content, hash: change.afterHash ?? item.hash }
            : item
        )
      );
      setChanges((current) => [change, ...current]);
      setNotice(`Saved ${tab.path}`);
    } catch (err) {
      setError(err instanceof Error ? err.message : "Could not save the file.");
    } finally {
      setSaving(false);
    }
  }, []);

  useEffect(() => {
    const handler = (event: KeyboardEvent) => {
      if ((event.ctrlKey || event.metaKey) && event.key.toLowerCase() === "s") {
        event.preventDefault();
        void saveActive();
      }
    };

    window.addEventListener("keydown", handler);
    return () => window.removeEventListener("keydown", handler);
  }, [saveActive]);

  async function openFile(path: string) {
    const existing = tabsRef.current.find((tab) => tab.path === path);
    if (existing) {
      setActivePath(path);
      return;
    }

    try {
      const file = await readFile(path);
      setTabs((current) => [
        ...current,
        {
          path: file.path,
          content: file.content,
          saved: file.content,
          hash: file.hash,
          truncated: file.truncated,
        },
      ]);
      setActivePath(file.path);
      if (file.truncated) setNotice("This file is large; only the first part is shown.");
    } catch (err) {
      setError(err instanceof Error ? err.message : "Could not open the file.");
    }
  }

  function closeTab(path: string) {
    const tab = tabsRef.current.find((item) => item.path === path);
    if (tab && tab.content !== tab.saved && !window.confirm(`Discard unsaved changes in ${path}?`))
      return;

    const next = tabsRef.current.filter((item) => item.path !== path);
    setTabs(next);
    if (activePathRef.current === path) {
      setActivePath(next.length > 0 ? next[next.length - 1].path : null);
    }
  }

  function updateActiveContent(value: string) {
    const path = activePathRef.current;
    if (!path) return;
    setTabs((current) =>
      current.map((item) => (item.path === path ? { ...item, content: value } : item))
    );
  }

  function toggleDirectory(path: string) {
    const next = new Set(expandedRef.current);
    if (next.has(path)) {
      next.delete(path);
    } else {
      next.add(path);
      if (!tree[path]) void loadTree(path).catch(() => undefined);
    }
    setExpanded(next);
    expandedRef.current = next;
  }

  async function startRun(prompt: string, mode: "chat" | "build") {
    const projectPath = projectRef.current;
    if (!projectPath) return;

    setBusy(true);
    setError(null);
    setNotice(null);
    setSteps([]);
    setLiveText("");

    try {
      const created = await api<WorkspaceRun>("/api/workspace/runs", {
        method: "POST",
        json: { projectPath, prompt, mode },
      });
      setRun(created);
      setRuns((current) => [created, ...current]);
      subscribe(created.id);
    } catch (err) {
      setError(err instanceof Error ? err.message : "Could not start the run.");
    } finally {
      setBusy(false);
    }
  }

  async function cancelRun() {
    if (!run) return;
    setBusy(true);
    try {
      await api(`/api/workspace/runs/${run.id}/cancel`, { method: "POST" });
      setNotice("Stopping the run…");
    } catch (err) {
      setError(err instanceof Error ? err.message : "Could not cancel the run.");
    } finally {
      setBusy(false);
    }
  }

  async function approvePlan(files: WorkspacePlanItem[]) {
    if (!run) return;
    setBusy(true);
    setError(null);
    try {
      await api(`/api/workspace/runs/${run.id}/plan`, { method: "POST", json: { files } });
      await api(`/api/workspace/runs/${run.id}/approve`, { method: "POST" });
      setRun((current) => (current ? { ...current, plan: files } : current));
      setNotice("Plan approved. Building files…");
    } catch (err) {
      setError(err instanceof Error ? err.message : "Could not approve the plan.");
    } finally {
      setBusy(false);
    }
  }

  async function undoChange(changeId: string) {
    const projectPath = projectRef.current;
    setUndoing(true);
    setError(null);
    try {
      await api(`/api/workspace/changes/${changeId}/undo`, { method: "POST" });
      if (projectPath) {
        await Promise.all([loadChanges(projectPath), refreshTree(projectPath)]);
      }
      await reloadCleanTabs();
      setNotice("Change undone.");
    } catch (err) {
      setError(err instanceof Error ? err.message : "Could not undo the change.");
    } finally {
      setUndoing(false);
    }
  }

  async function createFile() {
    const projectPath = projectRef.current;
    if (!projectPath) return;

    const name = window.prompt("New file path (relative to the project)", "index.html");
    if (!name) return;

    const path = `${projectPath}/${name.replace(/\\/g, "/").replace(/^\/+/, "")}`;
    try {
      await api("/api/workspace/file", {
        method: "PUT",
        json: { path, content: "", projectPath },
      });
      await refreshTree(projectPath);
      await openFile(path);
      setNotice(`Created ${path}`);
    } catch (err) {
      setError(err instanceof Error ? err.message : "Could not create the file.");
    }
  }

  async function createFolder() {
    const projectPath = projectRef.current;
    if (!projectPath) return;

    const name = window.prompt("New folder path (relative to the project)", "src");
    if (!name) return;

    const path = `${projectPath}/${name.replace(/\\/g, "/").replace(/^\/+/, "")}`;
    try {
      await api("/api/workspace/folders", { method: "POST", json: { path } });
      await refreshTree(projectPath);
      setNotice(`Created ${path}`);
    } catch (err) {
      setError(err instanceof Error ? err.message : "Could not create the folder.");
    }
  }

  const activeTab = tabs.find((tab) => tab.path === activePath) ?? null;
  const dirtyPaths = new Set(tabs.filter((tab) => tab.content !== tab.saved).map((tab) => tab.path));
  const modelReady = inference?.running ?? false;
  const runActive = run ? isRunActive(run.status) : false;
  const editorReadOnly = runActive;
  const projectName = project ? project.split("/").pop() : null;
  const contextTooSmall =
    settings && root && settings.contextSize < root.requiredContextSize ? settings.contextSize : null;

  return (
    <div className="flex flex-col gap-3 xl:h-[calc(100dvh-3rem)]">
      <PageHeader
        eyebrow="Code agent"
        title="Workspace"
        description={
          root ? (
            <>
              Files live in{" "}
              <span className="font-mono text-[11.5px] text-muted">{root.displayRoot}</span>. The
              agent reads and writes files only — no shell commands.
            </>
          ) : (
            "Pick a folder and let the local model build or edit a project."
          )
        }
        actions={
          <>
            <button type="button" onClick={() => setPickerOpen(true)} className={btn.ghost}>
              <Icon name="folder" className="h-3.5 w-3.5" />
              Open folder
            </button>
            {project && (
              <>
                <button type="button" onClick={() => void createFile()} className={btn.ghost}>
                  <Icon name="plus" className="h-3.5 w-3.5" />
                  New file
                </button>
                <button type="button" onClick={() => void createFolder()} className={btn.ghost}>
                  <Icon name="folder" className="h-3.5 w-3.5" />
                  New folder
                </button>
              </>
            )}
          </>
        }
      />

      {!modelReady && (
        <div className="flex flex-wrap items-center justify-between gap-2 rounded-lg border border-warn/30 bg-warn/[0.08] px-3.5 py-2 text-[12px] text-warn">
          <span className="flex items-center gap-2">
            <Icon name="warning" className="h-3.5 w-3.5" />
            No model is loaded, so the agent cannot run.
          </span>
          <Link href="/models" className="font-medium underline underline-offset-2">
            Load a model
          </Link>
        </div>
      )}

      {contextTooSmall && (
        <div className="flex flex-wrap items-center justify-between gap-2 rounded-lg border border-warn/30 bg-warn/[0.08] px-3.5 py-2 text-[12px] text-warn">
          <span className="flex items-center gap-2">
            <Icon name="warning" className="h-3.5 w-3.5" />
            Model context is {contextTooSmall}; coding works best at {root?.requiredContextSize}.
          </span>
          <Link href="/settings" className="font-medium underline underline-offset-2">
            Raise it in Settings
          </Link>
        </div>
      )}

      {root && (!root.exists || !root.writable) && (
        <div className="rounded-lg border border-danger/30 bg-danger/[0.08] px-3.5 py-2 text-[12px] text-danger">
          {!root.exists
            ? "The workspace folder is not mounted. Create it on the host and restart the stack."
            : "The workspace folder is not writable by the backend container."}
        </div>
      )}

      <ErrorNote message={error} />
      <Notice message={notice} />

      <div className="grid min-h-0 flex-1 grid-cols-1 gap-3 xl:grid-cols-[15rem_minmax(0,1fr)_22rem]">
        <aside className="flex max-h-60 min-h-0 flex-col overflow-hidden rounded-card border border-line bg-card xl:max-h-none">
          <header className="flex items-center justify-between gap-2 border-b border-line px-3 py-2">
            <span className="min-w-0 truncate font-mono text-[10px] uppercase tracking-[0.14em] text-muted">
              {projectName ?? "No folder"}
            </span>
            {project && (
              <button
                type="button"
                onClick={() => void refreshTree(project)}
                aria-label="Refresh files"
                className="grid h-6 w-6 shrink-0 place-items-center rounded-md border border-line text-muted transition-colors hover:text-fg"
              >
                <Icon name="refresh" className="h-3 w-3" />
              </button>
            )}
          </header>

          {project ? (
            <FileTree
              project={project}
              tree={tree}
              expanded={expanded}
              activePath={activePath}
              dirty={dirtyPaths}
              loading={treeLoading}
              onToggle={toggleDirectory}
              onOpen={(path) => void openFile(path)}
            />
          ) : (
            <div className="p-3">
              <button
                type="button"
                onClick={() => setPickerOpen(true)}
                className={`${btn.ghost} w-full justify-center`}
              >
                <Icon name="folder" className="h-3.5 w-3.5" />
                Choose a folder
              </button>
            </div>
          )}

          {root && (
            <footer className="truncate border-t border-line px-2.5 py-1.5 font-mono text-[9.5px] text-muted/60">
              {root.displayRoot}
            </footer>
          )}
        </aside>

        <section className="flex min-h-[24rem] min-w-0 flex-col overflow-hidden rounded-card border border-line bg-card xl:min-h-0">
          {tabs.length > 0 && (
            <div className="flex shrink-0 items-stretch overflow-x-auto border-b border-line bg-shell/40">
              {tabs.map((tab) => {
                const isActive = tab.path === activePath;
                const isDirty = tab.content !== tab.saved;

                return (
                  <div
                    key={tab.path}
                    className={`flex shrink-0 items-center gap-1 border-r border-line px-2 py-1.5 text-[11.5px] ${
                      isActive ? "bg-card text-fg" : "text-muted hover:bg-raised/40"
                    }`}
                  >
                    <button
                      type="button"
                      onClick={() => setActivePath(tab.path)}
                      title={tab.path}
                      className="max-w-40 truncate font-mono text-[10.5px]"
                    >
                      {tab.path.split("/").pop()}
                    </button>
                    {isDirty && <span className="h-1.5 w-1.5 rounded-full bg-accent" title="Unsaved" />}
                    <button
                      type="button"
                      onClick={() => closeTab(tab.path)}
                      aria-label={`Close ${tab.path}`}
                      className="grid h-5 w-5 place-items-center rounded text-muted/70 transition-colors hover:bg-raised hover:text-fg"
                    >
                      <Icon name="close" className="h-3 w-3" />
                    </button>
                  </div>
                );
              })}
            </div>
          )}

          {activeTab ? (
            <>
              <div className="flex shrink-0 items-center justify-between gap-2 border-b border-line px-3 py-1.5">
                <span className="min-w-0 truncate font-mono text-[10.5px] text-muted" title={activeTab.path}>
                  {activeTab.path}
                </span>
                <div className="flex shrink-0 items-center gap-2">
                  {editorReadOnly && <Badge tone="warn">agent running</Badge>}
                  {activeTab.content !== activeTab.saved && <Badge tone="warn">unsaved</Badge>}
                  <button
                    type="button"
                    onClick={() => void saveActive()}
                    disabled={saving || editorReadOnly || activeTab.content === activeTab.saved}
                    className={`${btn.ghost} px-2.5 py-1 text-[11.5px]`}
                    title="Save (Ctrl+S)"
                  >
                    {saving ? <Spinner className="h-3 w-3" /> : <Icon name="save" className="h-3 w-3" />}
                    Save
                  </button>
                </div>
              </div>

              <div className="min-h-0 flex-1">
                <CodeEditor
                  path={activeTab.path}
                  value={activeTab.content}
                  readOnly={editorReadOnly}
                  onChange={updateActiveContent}
                />
              </div>
            </>
          ) : (
            <div className="flex flex-1 items-center justify-center p-6">
              <Empty
                title={project ? "No file open" : "No project selected"}
                hint={
                  project
                    ? "Pick a file from the tree, or ask the agent to create one."
                    : "Choose a folder to start editing and generating files."
                }
              />
            </div>
          )}

          <ChangeLog
            changes={changes}
            open={changesOpen}
            busy={undoing}
            onToggle={() => setChangesOpen((value) => !value)}
            onUndo={undoChange}
          />
        </section>

        <AgentPanel
          run={run}
          steps={steps}
          liveText={liveText}
          runs={runs}
          modelReady={modelReady}
          busy={busy}
          error={null}
          onStart={startRun}
          onCancel={cancelRun}
          onApprove={approvePlan}
          onSelectRun={(runId) => void attachRun(runId)}
          onClearRun={() => {
            abortRef.current?.abort();
            setRun(null);
            setSteps([]);
            setLiveText("");
          }}
        />
      </div>

      <FolderPicker
        open={pickerOpen}
        root={root}
        initialPath={project ?? ""}
        onClose={() => setPickerOpen(false)}
        onSelect={(path) => {
          setPickerOpen(false);
          void openProject(path);
        }}
      />
    </div>
  );
}
