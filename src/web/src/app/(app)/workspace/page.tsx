"use client";

import Link from "next/link";
import { useCallback, useEffect, useRef, useState } from "react";
import { ApiError, api } from "@/lib/api";
import type {
  AppSettings,
  WorkspaceChange,
  WorkspaceEntry,
  WorkspacePlanItem,
  WorkspaceRootInfo,
  WorkspaceRun,
} from "@/lib/types";
import { ConfirmDialog } from "@/components/admin/Dialog";
import { Loading, LoadFailed, Messages } from "@/components/admin/feedback";
import { errorText, useRemote } from "@/components/admin/remote";
import { useInference } from "@/components/admin/useInference";
import { Badge, Empty, Icon, PageHeader, Spinner, btn } from "@/components/ui";
import AgentPanel from "@/components/workspace/AgentPanel";
import ChangeLog from "@/components/workspace/ChangeLog";
import CodeEditor from "@/components/workspace/CodeEditor";
import FileTree from "@/components/workspace/FileTree";
import FolderPicker from "@/components/workspace/FolderPicker";
import PathDialog from "@/components/workspace/PathDialog";
import { isDirty, recall } from "@/components/workspace/tabs";
import { isRunActive, useAgentRun } from "@/components/workspace/useAgentRun";
import { readFile, useEditorTabs } from "@/components/workspace/useEditorTabs";

const PROJECT_KEY = "rudra.workspace.project";

type Pane = "files" | "editor" | "agent";
type Task = { prompt: string; mode: WorkspaceRun["mode"] };

const fileName = (path: string) => path.split("/").pop() ?? path;

export default function WorkspacePage() {
  const [root, setRoot] = useState<WorkspaceRootInfo | null>(null);
  const [rootError, setRootError] = useState<string | null>(null);
  const [attempt, setAttempt] = useState(0);
  const [project, setProject] = useState<string | null>(null);
  const [tree, setTree] = useState<Record<string, WorkspaceEntry[]>>({});
  const [treeLoading, setTreeLoading] = useState<Set<string>>(new Set());
  const [treeFailed, setTreeFailed] = useState<Set<string>>(new Set());
  const [expanded, setExpanded] = useState<Set<string>>(new Set());
  const [changes, setChanges] = useState<WorkspaceChange[]>([]);
  const [runs, setRuns] = useState<WorkspaceRun[]>([]);
  const [undoing, setUndoing] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [runError, setRunError] = useState<string | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const [pane, setPane] = useState<Pane>("files");
  const [changesOpen, setChangesOpen] = useState(true);
  const [pickerOpen, setPickerOpen] = useState(false);
  const [creating, setCreating] = useState<"file" | "folder" | null>(null);
  const [conflictPath, setConflictPath] = useState<string | null>(null);
  const [closingPath, setClosingPath] = useState<string | null>(null);
  const [unsavedTask, setUnsavedTask] = useState<Task | null>(null);

  const projectRef = useRef<string | null>(null);
  const expandedRef = useRef<Set<string>>(new Set());

  const { data: settings } = useRemote<AppSettings>("/api/settings", "Could not load the settings.", 30_000);
  const { phase: modelPhase } = useInference();
  const editor = useEditorTabs();
  const { openProject: openTabs, sync: syncTabs, open: openTab, save: saveTab } = editor;

  /* ------------------------------------------------------------ project data */

  const loadTree = useCallback(async (directory: string) => {
    const mark = (set: typeof setTreeLoading, on: boolean) =>
      set((current) => {
        const next = new Set(current);
        if (on) next.add(directory);
        else next.delete(directory);
        return next;
      });

    mark(setTreeLoading, true);
    try {
      const entries = await api<WorkspaceEntry[]>(
        `/api/workspace/tree?path=${encodeURIComponent(directory)}`
      );
      setTree((current) => ({ ...current, [directory]: entries }));
      mark(setTreeFailed, false);
    } catch (err) {
      mark(setTreeFailed, true);
      throw err;
    } finally {
      mark(setTreeLoading, false);
    }
  }, []);

  const refreshTree = useCallback(
    async (projectPath: string) => {
      const directories = new Set([projectPath, ...expandedRef.current]);
      await Promise.all(Array.from(directories, (path) => loadTree(path).catch(() => undefined)));
    },
    [loadTree]
  );

  const loadChanges = useCallback(async (projectPath: string) => {
    const list = await api<WorkspaceChange[]>(
      `/api/workspace/changes?path=${encodeURIComponent(projectPath)}`
    );
    if (projectRef.current === projectPath) setChanges(list);
  }, []);

  const loadRuns = useCallback(async (projectPath: string) => {
    const list = await api<WorkspaceRun[]>(
      `/api/workspace/runs?projectPath=${encodeURIComponent(projectPath)}`
    );
    if (projectRef.current === projectPath) setRuns(list);
    return list;
  }, []);

  const onAgentFiles = useCallback(
    (change?: WorkspaceChange) => {
      const projectPath = projectRef.current;
      if (!projectPath) return;
      void refreshTree(projectPath);
      void loadChanges(projectPath).catch(() => undefined);
      if (!change) void loadRuns(projectPath).catch(() => undefined);
      void syncTabs(change ? [change.path, change.previousPath ?? change.path] : undefined);
    },
    [refreshTree, loadChanges, loadRuns, syncTabs]
  );

  const agent = useAgentRun(onAgentFiles);
  const { run, attach, clear: clearRun } = agent;

  const openProject = useCallback(
    async (projectPath: string) => {
      projectRef.current = projectPath;
      expandedRef.current = new Set([projectPath]);
      setProject(projectPath);
      setExpanded(expandedRef.current);
      setTree({});
      setTreeFailed(new Set());
      setChanges([]);
      setRuns([]);
      setError(null);
      setRunError(null);
      setNotice(null);
      clearRun();
      openTabs(projectPath);
      const isCurrent = () => projectRef.current === projectPath;

      try {
        await loadTree(projectPath);
        localStorage.setItem(PROJECT_KEY, projectPath);
        if (!isCurrent()) return;

        void syncTabs();
        const [list] = await Promise.all([loadRuns(projectPath), loadChanges(projectPath)]);
        const active = list.find((item) => isRunActive(item.status));
        if (active && isCurrent()) await attach(active.id);
      } catch (err) {
        if (!isCurrent()) return;
        setError(errorText(err, "Could not open the project."));
        if (err instanceof ApiError && err.status === 404) {
          // The folder was moved or deleted.
          localStorage.removeItem(PROJECT_KEY);
          projectRef.current = null;
          setProject(null);
          openTabs(null);
          setPickerOpen(true);
        }
      }
    },
    [attach, clearRun, loadChanges, loadRuns, loadTree, openTabs, syncTabs]
  );

  useEffect(() => {
    let alive = true;
    api<WorkspaceRootInfo>("/api/workspace/root")
      .then((info) => {
        if (!alive) return;
        setRoot(info);
        const saved = localStorage.getItem(PROJECT_KEY);
        if (saved) void openProject(saved);
        else setPickerOpen(true);
      })
      .catch((err) => {
        if (!alive) return;
        setRootError(
          err instanceof ApiError && err.status === 403
            ? "Only an administrator can use the workspace."
            : errorText(err, "Could not open the workspace.")
        );
      });
    return () => {
      // Replies that arrive after leaving the page no longer belong to an open project.
      alive = false;
      projectRef.current = null;
    };
  }, [openProject, attempt]);

  useEffect(() => {
    if (!notice) return;
    const timer = setTimeout(() => setNotice(null), 6_000);
    return () => clearTimeout(timer);
  }, [notice]);

  /* ------------------------------------------------------------------ editor */

  const { tabs, activePath } = editor;
  const activeTab = tabs.find((tab) => tab.path === activePath) ?? null;
  const conflict = tabs.find((tab) => tab.path === conflictPath) ?? null;
  const dirtyPaths = new Set(tabs.filter(isDirty).map((tab) => tab.path));
  const runActive = run ? isRunActive(run.status) : false;

  /** Returns true when the file is safe on disk. A version conflict opens the dialog instead. */
  const save = useCallback(
    async (path: string): Promise<boolean> => {
      setError(null);
      try {
        const change = await saveTab(path);
        if (change) {
          setChanges((current) => [change, ...current]);
          setNotice(`Saved ${fileName(path)}.`);
        }
        return true;
      } catch (err) {
        if (err instanceof ApiError && err.status === 409 && project) {
          await syncTabs([path]);
          const tab = recall(project).tabs.find((item) => item.path === path);
          if (!tab || !isDirty(tab)) return true;
          if (tab.disk !== "same") {
            setConflictPath(path);
            return false;
          }
        }
        setError(errorText(err, `Could not save ${fileName(path)}.`));
        return false;
      }
    },
    [project, saveTab, syncTabs]
  );

  async function overwrite(path: string) {
    const change = await saveTab(path, true);
    if (!change) throw new Error("This file cannot be saved right now.");
    setChanges((current) => [change, ...current]);
    setNotice(`Saved ${fileName(path)}.`);
    if (project) await refreshTree(project);
  }

  useEffect(() => {
    const onKeyDown = (event: KeyboardEvent) => {
      if (!(event.ctrlKey || event.metaKey) || event.altKey || event.key.toLowerCase() !== "s") return;
      event.preventDefault();
      if (event.repeat || !activePath || document.querySelector("dialog[open]")) return;
      if (runActive) setNotice("The agent is working. Save when it has finished.");
      else void save(activePath);
    };

    window.addEventListener("keydown", onKeyDown);
    return () => window.removeEventListener("keydown", onKeyDown);
  }, [activePath, runActive, save]);

  async function openFile(path: string) {
    setError(null);
    setPane("editor");
    try {
      await openTab(path);
    } catch (err) {
      setError(errorText(err, `Could not open ${fileName(path)}.`));
    }
  }

  function closeTab(path: string) {
    if (dirtyPaths.has(path)) setClosingPath(path);
    else editor.close(path);
  }

  function toggleDirectory(path: string) {
    const next = new Set(expandedRef.current);
    if (!next.delete(path)) {
      next.add(path);
      if (!tree[path]) void loadTree(path).catch(() => undefined);
    }
    expandedRef.current = next;
    setExpanded(next);
  }

  async function createEntry(kind: "file" | "folder", relative: string) {
    if (!project) return;
    const path = `${project}/${relative}`;

    if (kind === "folder") {
      await api("/api/workspace/folders", { method: "POST", json: { path } });
    } else {
      // Writing without a hash replaces the file, so make sure that there is none.
      const exists = await readFile(path).then(
        () => true,
        (err) => {
          if (!(err instanceof ApiError)) throw err;
          if (err.status === 404) return false;
          if (err.status === 400 || err.status === 415) return true;
          throw err;
        }
      );
      if (exists) throw new Error("Something with this name already exists.");
      await api("/api/workspace/file", { method: "PUT", json: { path, content: "", projectPath: project } });
    }

    const folders = relative.split("/").filter(Boolean);
    if (kind === "file") folders.pop();
    expandedRef.current = new Set(expandedRef.current);
    folders.forEach((_, index) =>
      expandedRef.current.add(`${project}/${folders.slice(0, index + 1).join("/")}`)
    );
    setExpanded(expandedRef.current);

    await Promise.all([refreshTree(project), loadChanges(project).catch(() => undefined)]);
    if (kind === "file") await openFile(path);
    setNotice(`Created ${relative}.`);
  }

  async function undoChange(changeId: string) {
    if (!project || undoing) return;
    setUndoing(changeId);
    setError(null);
    try {
      await api(`/api/workspace/changes/${changeId}/undo`, { method: "POST" });
      setNotice("Change undone.");
    } catch (err) {
      setError(errorText(err, "Could not undo the change."));
    } finally {
      await Promise.all([loadChanges(project).catch(() => undefined), refreshTree(project), syncTabs()]);
      setUndoing(null);
    }
  }

  /* --------------------------------------------------------------------- runs */

  const act = async (action: () => Promise<unknown>, fallback: string) => {
    setRunError(null);
    try {
      await action();
    } catch (err) {
      setRunError(errorText(err, fallback));
    }
  };

  const startRun = (task: Task) =>
    act(async () => {
      if (!project) return;
      const created = await agent.start(project, task.prompt, task.mode);
      if (created && projectRef.current === project) setRuns((current) => [created, ...current]);
    }, "Could not start the run.");

  async function saveAllAndRun(task: Task) {
    for (const tab of tabs.filter((item) => isDirty(item) && !item.truncated)) {
      if (!(await save(tab.path))) return;
    }
    await startRun(task);
  }

  const requiredContext = root?.requiredContextSize ?? 0;
  const contextTooSmall = settings !== null && settings.contextSize < requiredContext;
  const rootUsable = root !== null && root.exists && root.writable;
  const visibleRuns = runs.map((item) => (item.id === run?.id ? run : item));

  if (!root) {
    return (
      <div className="space-y-5">
        <PageHeader eyebrow="code agent" title="Workspace" />
        {rootError ? (
          <LoadFailed
            message={rootError}
            onRetry={() => {
              setRootError(null);
              setAttempt((count) => count + 1);
            }}
          />
        ) : (
          <Loading label="Opening the workspace…" />
        )}
      </div>
    );
  }

  const paneClass = (name: Pane, height: string) => `${pane === name ? "flex" : "hidden"} ${height} xl:flex xl:h-auto`;

  return (
    <div className="flex flex-col gap-3 xl:h-[calc(100dvh-3rem)]">
      <PageHeader
        eyebrow="code agent"
        title="Workspace"
        description={
          <>
            Files are in <span className="font-mono text-[12px] [overflow-wrap:anywhere]">{root.displayRoot}</span>.
            Every change can be undone.
          </>
        }
        actions={
          <>
            <button type="button" onClick={() => setPickerOpen(true)} className={btn.ghost}>
              <Icon name="folder" className="h-3.5 w-3.5" />
              Open folder
            </button>
            {project && (
              <>
                <button type="button" onClick={() => setCreating("file")} className={btn.ghost}>
                  <Icon name="plus" className="h-3.5 w-3.5" />
                  New file
                </button>
                <button type="button" onClick={() => setCreating("folder")} className={btn.ghost}>
                  <Icon name="plus" className="h-3.5 w-3.5" />
                  New folder
                </button>
              </>
            )}
          </>
        }
      />

      {(modelPhase === "off" || modelPhase === "failed") && (
        <Hint href="/models" link="Open Models">
          The agent needs a model, and {modelPhase === "failed" ? "the last one could not be loaded" : "none is loaded"}.
        </Hint>
      )}
      {contextTooSmall && (
        <Hint href="/settings" link="Open Settings">
          The agent needs a context size of at least {requiredContext} tokens. It is {settings.contextSize} now. Raise
          it in Settings, then reload the model.
        </Hint>
      )}
      {!rootUsable && (
        <p className="rounded-lg border border-danger/30 bg-danger/[0.08] px-3.5 py-2 text-[12.5px] text-danger">
          {root.exists
            ? "The server cannot write to the workspace folder. Check the folder permissions."
            : "The workspace folder does not exist on the server. Create it and restart."}
        </p>
      )}

      <Messages error={error} notice={notice} />

      <div
        role="group"
        aria-label="Shown panel"
        className="grid grid-cols-3 gap-1 rounded-lg border border-line bg-shell p-1 xl:hidden"
      >
        <PaneButton current={pane} name="files" onSelect={setPane}>
          Files
        </PaneButton>
        <PaneButton current={pane} name="editor" onSelect={setPane}>
          Editor
          {dirtyPaths.size > 0 && <Badge tone="warn">{dirtyPaths.size} unsaved</Badge>}
        </PaneButton>
        <PaneButton current={pane} name="agent" onSelect={setPane}>
          Agent
          {run?.status === "AwaitingPlanApproval" ? (
            <Badge tone="warn">Check</Badge>
          ) : (
            runActive && <Spinner className="h-3 w-3 text-accent" />
          )}
        </PaneButton>
      </div>

      <div className="grid min-h-0 flex-1 grid-cols-1 gap-3 xl:grid-cols-[15rem_minmax(0,1fr)_22rem] xl:grid-rows-[minmax(0,1fr)]">
        <aside
          aria-label="Files"
          className={`min-h-0 flex-col overflow-hidden rounded-card border border-line bg-card ${paneClass("files", "h-[65dvh]")}`}
        >
          <header className="flex items-center justify-between gap-2 border-b border-line px-3 py-2">
            <h2 className="min-w-0 truncate text-[12.5px] font-semibold text-fg" title={project ?? undefined}>
              {project ? fileName(project) : "Files"}
            </h2>
            {project && (
              <button
                type="button"
                onClick={() => void refreshTree(project)}
                aria-label="Refresh files"
                title="Refresh files"
                className="grid h-7 w-7 shrink-0 place-items-center rounded-md border border-line text-muted transition-colors hover:text-fg"
              >
                <Icon name="refresh" className="h-3.5 w-3.5" />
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
              failed={treeFailed}
              onToggle={toggleDirectory}
              onOpen={(path) => void openFile(path)}
              onRetry={(directory) => void loadTree(directory).catch(() => undefined)}
            />
          ) : (
            <div className="space-y-3 p-3">
              <p className="text-[12px] leading-relaxed text-muted">
                A project is a folder inside the workspace. Choose one to see its files.
              </p>
              <button type="button" onClick={() => setPickerOpen(true)} className={`${btn.primary} w-full`}>
                <Icon name="folder" className="h-3.5 w-3.5" />
                Choose a folder
              </button>
            </div>
          )}
        </aside>

        <section
          aria-label="Editor"
          className={`min-h-0 min-w-0 flex-col overflow-hidden rounded-card border border-line bg-card ${paneClass("editor", "h-[72dvh]")}`}
        >
          {tabs.length > 0 && (
            <div className="flex shrink-0 items-stretch overflow-x-auto border-b border-line bg-shell/40">
              {tabs.map((tab) => (
                <div
                  key={tab.path}
                  className={`flex shrink-0 items-center gap-1 border-r border-line pl-3 pr-1 ${
                    tab.path === activePath ? "bg-card text-fg" : "text-muted hover:bg-raised/40"
                  }`}
                >
                  <button
                    type="button"
                    onClick={() => editor.activate(tab.path)}
                    aria-current={tab.path === activePath ? "true" : undefined}
                    title={tab.path}
                    className="max-w-40 truncate py-2 font-mono text-[11.5px]"
                  >
                    {fileName(tab.path)}
                  </button>
                  {isDirty(tab) && (
                    <span className="h-1.5 w-1.5 rounded-full bg-accent" title="Not saved">
                      <span className="sr-only">not saved</span>
                    </span>
                  )}
                  <button
                    type="button"
                    onClick={() => closeTab(tab.path)}
                    aria-label={`Close ${fileName(tab.path)}`}
                    className="grid h-7 w-7 place-items-center rounded text-muted transition-colors hover:bg-raised hover:text-fg"
                  >
                    <Icon name="close" className="h-3 w-3" />
                  </button>
                </div>
              ))}
            </div>
          )}

          {activeTab ? (
            <>
              <div className="flex shrink-0 items-center justify-between gap-2 border-b border-line px-3 py-1.5">
                <span className="min-w-0 truncate font-mono text-[11.5px] text-muted" title={activeTab.path}>
                  {activeTab.path}
                </span>
                <div className="flex shrink-0 items-center gap-2">
                  {runActive ? (
                    <Badge tone="warn">Read-only while the agent works</Badge>
                  ) : activeTab.truncated ? (
                    <Badge tone="warn">Read-only</Badge>
                  ) : (
                    isDirty(activeTab) && <Badge tone="warn">Not saved</Badge>
                  )}
                  <button
                    type="button"
                    onClick={() => void save(activeTab.path)}
                    disabled={editor.savingPath !== null || runActive || !isDirty(activeTab)}
                    className={`${btn.ghost} !px-2.5 !py-1 !text-[12px]`}
                    title="Save (Ctrl+S)"
                  >
                    {editor.savingPath === activeTab.path ? (
                      <Spinner className="h-3 w-3" />
                    ) : (
                      <Icon name="save" className="h-3 w-3" />
                    )}
                    Save
                  </button>
                </div>
              </div>

              {activeTab.truncated && (
                <FileNote>
                  This file is large, so only its first part is shown. Editing is off to keep the rest safe.
                </FileNote>
              )}
              {activeTab.disk !== "same" && (
                <FileNote action="Decide" onAction={() => setConflictPath(activeTab.path)} disabled={runActive}>
                  {activeTab.disk === "missing"
                    ? "This file was deleted or moved. This tab still has your text."
                    : "This file changed on disk while you had unsaved text here."}
                </FileNote>
              )}

              <div className="min-h-0 flex-1">
                <CodeEditor
                  key={activeTab.path}
                  path={activeTab.path}
                  value={activeTab.content}
                  readOnly={runActive || activeTab.truncated}
                  onChange={editor.edit}
                />
              </div>
            </>
          ) : (
            <div className="flex flex-1 items-center justify-center p-6">
              <Empty
                title={project ? "No file open" : "No project open"}
                hint={
                  project
                    ? "Choose a file from the list, or ask the agent to write one."
                    : "Choose a folder to edit its files or to let the agent work in it."
                }
              />
            </div>
          )}

          {project && (
            <ChangeLog
              changes={changes}
              open={changesOpen}
              undoing={undoing}
              disabled={runActive}
              onToggle={() => setChangesOpen((value) => !value)}
              onUndo={(changeId) => void undoChange(changeId)}
            />
          )}
        </section>

        <AgentPanel
          key={project}
          className={paneClass("agent", "h-[72dvh]")}
          run={run}
          steps={agent.steps}
          liveText={agent.liveText}
          runs={visibleRuns}
          modelPhase={modelPhase}
          canStart={project !== null && modelPhase === "ready" && !contextTooSmall && rootUsable}
          starting={agent.starting}
          stopping={agent.stopping}
          approving={agent.approving}
          reconnecting={agent.reconnecting}
          error={runError}
          onStart={(prompt, mode) => {
            if (dirtyPaths.size > 0) setUnsavedTask({ prompt, mode });
            else void startRun({ prompt, mode });
          }}
          onStop={() => void act(agent.stop, "Could not stop the run.")}
          onApprove={(files: WorkspacePlanItem[]) =>
            void act(() => agent.approve(files), "Could not approve the plan.")
          }
          onSelectRun={(runId) => void act(() => attach(runId), "Could not open that run.")}
          onClearRun={() => {
            setRunError(null);
            clearRun();
          }}
        />
      </div>

      {pickerOpen && (
        <FolderPicker
          root={root}
          initialPath={project ?? ""}
          onClose={() => setPickerOpen(false)}
          onSelect={(path) => {
            setPickerOpen(false);
            if (path === project) return;
            const kept = dirtyPaths.size > 0 && project ? fileName(project) : null;
            void openProject(path);
            if (kept) setNotice(`Your unsaved changes in ${kept} are kept. Open it again to continue.`);
          }}
        />
      )}

      {creating && (
        <PathDialog
          kind={creating}
          onCreate={(path) => createEntry(creating, path)}
          onClose={() => setCreating(null)}
        />
      )}

      {conflict && conflict.disk !== "same" && (
        <ConfirmDialog
          title={conflict.disk === "missing" ? "This file no longer exists" : "This file changed on disk"}
          tone="primary"
          confirmLabel={conflict.disk === "missing" ? "Create it again" : "Save my version"}
          cancelLabel="Keep editing"
          alternative={
            conflict.disk === "changed"
              ? { label: "Use the disk version", run: () => editor.loadFromDisk(conflict.path) }
              : { label: "Close the tab", run: () => editor.close(conflict.path) }
          }
          onConfirm={() => overwrite(conflict.path)}
          onClose={() => setConflictPath(null)}
        >
          <p className="[overflow-wrap:anywhere]">
            <span className="font-mono text-[12.5px] text-fg">{conflict.path}</span>{" "}
            {conflict.disk === "missing"
              ? "was deleted or moved after you opened it. Create it again with the text in this tab, or close the tab and lose that text."
              : "was changed by the agent or another program after you opened it."}
          </p>
          {conflict.disk === "changed" && (
            <p>
              Saving replaces the version on disk; you can undo that under Changes. Using the disk version drops your
              unsaved text for good.
            </p>
          )}
        </ConfirmDialog>
      )}

      {closingPath && (
        <ConfirmDialog
          title="Close without saving?"
          confirmLabel="Discard changes"
          cancelLabel="Keep editing"
          onConfirm={() => editor.close(closingPath)}
          onClose={() => setClosingPath(null)}
        >
          <p className="[overflow-wrap:anywhere]">
            Your changes in <span className="font-mono text-[12.5px] text-fg">{closingPath}</span> are not saved and
            will be lost.
          </p>
        </ConfirmDialog>
      )}

      {unsavedTask && (
        <ConfirmDialog
          title="Save your changes first?"
          tone="primary"
          confirmLabel="Save and run"
          alternative={{ label: "Run without saving", run: () => startRun(unsavedTask) }}
          onConfirm={() => saveAllAndRun(unsavedTask)}
          onClose={() => setUnsavedTask(null)}
        >
          <p>
            The agent works with the saved files. {dirtyPaths.size}{" "}
            {dirtyPaths.size === 1 ? "file has" : "files have"} changes that it cannot see yet.
          </p>
        </ConfirmDialog>
      )}
    </div>
  );
}

function Hint({ href, link, children }: { href: string; link: string; children: React.ReactNode }) {
  return (
    <div className="flex flex-wrap items-center justify-between gap-x-4 gap-y-1 rounded-lg border border-warn/30 bg-warn/[0.08] px-3.5 py-2 text-[12.5px] text-warn">
      <p className="flex min-w-0 flex-1 basis-60 items-start gap-2">
        <Icon name="warning" className="mt-0.5 h-3.5 w-3.5 shrink-0" />
        <span>{children}</span>
      </p>
      <Link href={href} className="font-medium underline underline-offset-2">
        {link}
      </Link>
    </div>
  );
}

function FileNote({
  children,
  action,
  onAction,
  disabled = false,
}: {
  children: React.ReactNode;
  action?: string;
  onAction?: () => void;
  disabled?: boolean;
}) {
  return (
    <div
      role="status"
      className="flex shrink-0 items-center justify-between gap-3 border-b border-warn/30 bg-warn/[0.08] px-3 py-1.5 text-[12px] text-warn"
    >
      <span>{children}</span>
      {action && (
        <button type="button" className={`${btn.ghost} shrink-0 !px-2.5 !py-1 !text-[12px]`} onClick={onAction} disabled={disabled}>
          {action}
        </button>
      )}
    </div>
  );
}

function PaneButton({
  current,
  name,
  onSelect,
  children,
}: {
  current: Pane;
  name: Pane;
  onSelect: (pane: Pane) => void;
  children: React.ReactNode;
}) {
  return (
    <button
      type="button"
      aria-pressed={current === name}
      onClick={() => onSelect(name)}
      className={`flex flex-wrap items-center justify-center gap-1.5 rounded-md px-2 py-2 text-[12.5px] font-medium transition-colors ${
        current === name ? "bg-raised text-fg" : "text-muted hover:text-fg"
      }`}
    >
      {children}
    </button>
  );
}
