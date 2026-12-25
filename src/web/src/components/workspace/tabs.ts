import type { WorkspaceFileContent } from "@/lib/types";

export type Tab = {
  path: string;
  /** Always with \n line ends, because that is what the editor returns. */
  content: string;
  saved: string;
  hash: string;
  /** Only the first part of the file is here, so it must never be saved. */
  truncated: boolean;
  /** Line ends of the file on disk, put back when saving. */
  eol: "\n" | "\r\n";
  /** How the file on disk compares with the version this tab started from. */
  disk: "same" | "changed" | "missing";
};

export type TabSession = { tabs: Tab[]; activePath: string | null };

export const isDirty = (tab: Tab) => tab.content !== tab.saved;

export function fromFile(file: WorkspaceFileContent): Tab {
  const content = file.content.replace(/\r\n?/g, "\n");
  return {
    path: file.path,
    content,
    saved: content,
    hash: file.hash,
    truncated: file.truncated,
    eol: file.content.includes("\r\n") ? "\r\n" : "\n",
    disk: "same",
  };
}

/**
 * Brings a tab in line with a fresh read of its file. `readFrom` is the hash the tab had when the
 * read started: if a save finished in between, the read is out of date and is ignored.
 */
export function mergeDisk(tab: Tab, fresh: Tab, readFrom: string): Tab {
  if (tab.hash !== readFrom) return tab;
  if (tab.hash === fresh.hash) return tab.disk === "same" ? tab : { ...tab, disk: "same" };
  if (!isDirty(tab) || tab.content === fresh.content) return fresh;
  return { ...tab, disk: "changed" };
}

/* ------------------------------------------------------------- open sessions */

// Open tabs per project. They outlive the page, so moving to Chat or to another project keeps
// unsaved text; unsaved tabs are also written to sessionStorage to survive a reload or sign-in.
const sessions = new Map<string, TabSession>();
const storageKey = (project: string) => `rudra.workspace.drafts:${project}`;
const empty: TabSession = { tabs: [], activePath: null };

export function recall(project: string): TabSession {
  const known = sessions.get(project);
  if (known) return known;

  try {
    const stored = JSON.parse(sessionStorage.getItem(storageKey(project)) ?? "null") as TabSession | null;
    if (!stored || !Array.isArray(stored.tabs) || stored.tabs.length === 0) return empty;
    const { tabs, activePath } = stored;
    return tabs.some((tab) => tab.path === activePath) ? stored : { tabs, activePath: tabs[0].path };
  } catch {
    return empty;
  }
}

export function remember(project: string, session: TabSession) {
  sessions.set(project, session);
}

export function persist(project: string) {
  const session = sessions.get(project);
  if (!session) return;
  const tabs = session.tabs.filter(isDirty);
  try {
    if (tabs.length === 0) sessionStorage.removeItem(storageKey(project));
    else sessionStorage.setItem(storageKey(project), JSON.stringify({ ...session, tabs }));
  } catch {
    /* storage is full or blocked: the copy in memory still covers moving between pages */
  }
}

export function anyUnsaved(): boolean {
  return Array.from(sessions.values()).some((session) => session.tabs.some(isDirty));
}
