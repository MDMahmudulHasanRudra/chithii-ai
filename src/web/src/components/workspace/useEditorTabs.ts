"use client";

import { useCallback, useEffect, useRef, useState } from "react";
import { ApiError, api } from "@/lib/api";
import type { WorkspaceChange, WorkspaceFileContent } from "@/lib/types";
import {
  anyUnsaved,
  fromFile,
  isDirty,
  mergeDisk,
  persist,
  recall,
  remember,
  type Tab,
  type TabSession,
} from "@/components/workspace/tabs";

const PERSIST_DELAY_MS = 400;

export function readFile(path: string): Promise<WorkspaceFileContent> {
  return api<WorkspaceFileContent>(`/api/workspace/file?path=${encodeURIComponent(path)}`);
}

/** What is on disk now. The API replaces a file only when it is told which version that is. */
async function currentHash(path: string): Promise<string | null> {
  try {
    return (await readFile(path)).hash;
  } catch (err) {
    if (err instanceof ApiError && err.status === 404) return null;
    throw err;
  }
}

/** The open files of the current project. Actions throw, so the page decides how to show a problem. */
export function useEditorTabs() {
  const [session, setSession] = useState<TabSession>({ tabs: [], activePath: null });
  const [savingPath, setSavingPath] = useState<string | null>(null);
  const projectRef = useRef<string | null>(null);
  const savingRef = useRef(new Set<string>());
  const openCount = useRef(0);
  const timer = useRef<ReturnType<typeof setTimeout> | undefined>(undefined);

  // `project` is explicit because a reply can arrive after the user moved to another project.
  const update = useCallback((project: string, change: (current: TabSession) => TabSession) => {
    const current = recall(project);
    const next = change(current);
    if (next === current) return;
    remember(project, next);
    if (projectRef.current !== project) {
      persist(project);
      return;
    }
    setSession(next);
    clearTimeout(timer.current);
    timer.current = setTimeout(() => persist(project), PERSIST_DELAY_MS);
  }, []);

  const updateTab = useCallback(
    (project: string, path: string, change: (tab: Tab) => Tab) =>
      update(project, (current) => ({
        ...current,
        tabs: current.tabs.map((tab) => (tab.path === path ? change(tab) : tab)),
      })),
    [update]
  );

  const flush = useCallback(() => {
    clearTimeout(timer.current);
    if (projectRef.current) persist(projectRef.current);
  }, []);

  useEffect(() => {
    const onUnload = (event: BeforeUnloadEvent) => {
      flush();
      if (anyUnsaved()) event.preventDefault();
    };
    window.addEventListener("beforeunload", onUnload);
    return () => {
      window.removeEventListener("beforeunload", onUnload);
      flush();
    };
  }, [flush]);

  /** Shows the tabs that were open in this project, including unsaved text. */
  const openProject = useCallback(
    (project: string | null) => {
      flush();
      projectRef.current = project;
      const next = project ? recall(project) : { tabs: [], activePath: null };
      if (project) remember(project, next);
      setSession(next);
    },
    [flush]
  );

  const open = useCallback(
    async (path: string) => {
      const project = projectRef.current;
      if (!project) return;
      const turn = ++openCount.current;
      if (!recall(project).tabs.some((tab) => tab.path === path)) {
        const tab = fromFile(await readFile(path));
        update(project, (current) =>
          current.tabs.some((item) => item.path === tab.path)
            ? current
            : { ...current, tabs: [...current.tabs, tab] }
        );
      }
      // A slow file must not jump in front of one the user opened after it.
      if (turn === openCount.current) update(project, (current) => ({ ...current, activePath: path }));
    },
    [update]
  );

  const activate = useCallback(
    (path: string) => {
      openCount.current += 1;
      if (projectRef.current) update(projectRef.current, (current) => ({ ...current, activePath: path }));
    },
    [update]
  );

  const close = useCallback(
    (path: string) => {
      if (!projectRef.current) return;
      update(projectRef.current, (current) => {
        const index = current.tabs.findIndex((tab) => tab.path === path);
        const tabs = current.tabs.filter((tab) => tab.path !== path);
        const neighbour = tabs[Math.min(index, tabs.length - 1)]?.path ?? null;
        return { tabs, activePath: current.activePath === path ? neighbour : current.activePath };
      });
    },
    [update]
  );

  const edit = useCallback(
    (path: string, content: string) => {
      if (projectRef.current) updateTab(projectRef.current, path, (tab) => ({ ...tab, content }));
    },
    [updateTab]
  );

  /** Compares open tabs with the disk. Clean tabs follow the disk, unsaved ones are only marked. */
  const sync = useCallback(
    async (paths?: string[]) => {
      const project = projectRef.current;
      if (!project) return;
      const targets = recall(project).tabs.filter((tab) => !paths || paths.includes(tab.path));

      await Promise.all(
        targets.map(async ({ path, hash }) => {
          try {
            const fresh = fromFile(await readFile(path));
            if (savingRef.current.has(path)) return;
            updateTab(project, path, (tab) => mergeDisk(tab, fresh, hash));
          } catch (err) {
            if (!(err instanceof ApiError) || err.status !== 404) return;
            updateTab(project, path, (tab) => (tab.hash === hash ? { ...tab, disk: "missing" } : tab));
          }
        })
      );
    },
    [updateTab]
  );

  /**
   * Saves one tab. Without `overwrite` the API answers 409 when the file changed on disk.
   * Returns null when there was nothing to do or a save of this file is already running.
   */
  const save = useCallback(
    async (path: string, overwrite = false): Promise<WorkspaceChange | null> => {
      const project = projectRef.current;
      const tab = project ? recall(project).tabs.find((item) => item.path === path) : undefined;
      if (!project || !tab || tab.truncated || savingRef.current.has(path)) return null;
      if (!overwrite && !isDirty(tab)) return null;

      savingRef.current.add(path);
      setSavingPath(path);
      try {
        const expectedHash = overwrite ? await currentHash(path) : tab.hash;
        const change = await api<WorkspaceChange>("/api/workspace/file", {
          method: "PUT",
          json: {
            path,
            content: tab.content.replaceAll("\n", tab.eol),
            expectedHash,
            projectPath: project,
          },
        });
        updateTab(project, path, (item) => ({
          ...item,
          saved: tab.content,
          hash: change.afterHash ?? item.hash,
          disk: "same",
        }));
        return change;
      } finally {
        savingRef.current.delete(path);
        setSavingPath(null);
      }
    },
    [updateTab]
  );

  /** Drops the unsaved text of a tab and shows the file as it is on disk. */
  const loadFromDisk = useCallback(
    async (path: string) => {
      const project = projectRef.current;
      if (!project) return;
      const fresh = fromFile(await readFile(path));
      updateTab(project, path, () => fresh);
    },
    [updateTab]
  );

  return { ...session, savingPath, openProject, open, activate, close, edit, sync, save, loadFromDisk };
}
