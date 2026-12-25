"use client";

import { useCallback, useEffect, useRef, useState } from "react";
import { api } from "@/lib/api";
import type { WorkspaceEntry, WorkspaceRootInfo } from "@/lib/types";
import { Dialog } from "@/components/admin/Dialog";
import { Messages } from "@/components/admin/feedback";
import { errorText } from "@/components/admin/remote";
import { pathError } from "@/components/admin/validation";
import { Icon, Spinner, btn, input } from "@/components/ui";

/** The API refuses an empty path; "." is the workspace itself. */
const listFolders = (path: string) =>
  api<WorkspaceEntry[]>(`/api/workspace/browse?path=${encodeURIComponent(path || ".")}`);

/** Render it only while it is open. */
export default function FolderPicker({
  root,
  initialPath,
  onClose,
  onSelect,
}: {
  root: WorkspaceRootInfo | null;
  initialPath: string;
  onClose: () => void;
  onSelect: (path: string) => void;
}) {
  const [current, setCurrent] = useState("");
  const [directories, setDirectories] = useState<WorkspaceEntry[] | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [newName, setNewName] = useState("");
  const [creating, setCreating] = useState(false);
  const latest = useRef(0);

  const browse = useCallback(async (path: string) => {
    const turn = ++latest.current;
    setLoading(true);
    setError(null);
    try {
      const entries = await listFolders(path);
      if (turn !== latest.current) return;
      setCurrent(path);
      setDirectories(entries);
    } catch (err) {
      if (turn === latest.current) setError(errorText(err, "Could not open that folder."));
    } finally {
      if (turn === latest.current) setLoading(false);
    }
  }, []);

  useEffect(() => {
    let alive = true;
    listFolders(initialPath)
      .then((entries) => ({ path: initialPath, entries }))
      // The last project may be gone; start at the workspace instead.
      .catch(async (err) => {
        if (!initialPath) throw err;
        return { path: "", entries: await listFolders("") };
      })
      .then((found) => {
        if (!alive) return;
        setCurrent(found.path);
        setDirectories(found.entries);
      })
      .catch((err) => alive && setError(errorText(err, "Could not open the workspace folder.")))
      .finally(() => alive && setLoading(false));
    return () => {
      alive = false;
    };
  }, [initialPath]);

  const parts = current ? current.split("/") : [];

  async function createFolder() {
    const name = newName.trim();
    if (!name || creating) return;
    const problem = pathError(name);
    if (problem) {
      setError(problem);
      return;
    }

    setCreating(true);
    setError(null);
    try {
      const path = current ? `${current}/${name}` : name;
      await api("/api/workspace/folders", { method: "POST", json: { path } });
      setNewName("");
      await browse(path);
    } catch (err) {
      setError(errorText(err, "Could not create the folder."));
    } finally {
      setCreating(false);
    }
  }

  const crumb = "rounded px-1.5 py-1 text-muted transition-colors hover:bg-raised hover:text-fg";
  const row =
    "flex w-full items-center gap-2 rounded-md px-2 py-2 text-left text-[12.5px] text-fg/90 transition-colors hover:bg-raised hover:text-fg";

  return (
    <Dialog title="Choose a project folder" className="max-w-lg" onClose={onClose}>
      <nav
        aria-label="Folder path"
        className="flex flex-wrap items-center gap-1 border-b border-line px-3 py-2 font-mono text-[11.5px]"
      >
        <button type="button" onClick={() => void browse("")} className={crumb} title={root?.displayRoot}>
          workspace
        </button>
        {parts.map((part, index) => (
          <span key={`${part}-${index}`} className="flex items-center gap-1">
            <span className="text-muted" aria-hidden="true">
              /
            </span>
            <button
              type="button"
              onClick={() => void browse(parts.slice(0, index + 1).join("/"))}
              className={crumb}
            >
              {part}
            </button>
          </span>
        ))}
        {loading && <Spinner className="ml-auto h-3.5 w-3.5 text-muted" />}
      </nav>

      <div className="h-64 overflow-y-auto px-2 py-2" aria-busy={loading}>
        {current && (
          <button type="button" onClick={() => void browse(parts.slice(0, -1).join("/"))} className={row}>
            <Icon name="undo" className="h-3.5 w-3.5 text-muted" />
            Up one folder
          </button>
        )}

        {directories?.map((entry) => (
          <button key={entry.path} type="button" onClick={() => void browse(entry.path)} className={row}>
            <Icon name="folder" className="h-3.5 w-3.5 shrink-0 text-accent" />
            <span className="truncate">{entry.name}</span>
          </button>
        ))}

        {directories?.length === 0 && (
          <p className="px-2 py-6 text-center text-[12.5px] text-muted">
            {current ? "No folders inside this one." : "No folders yet. Create one below."}
          </p>
        )}
        {!directories && loading && (
          <p className="px-2 py-6 text-center text-[12.5px] text-muted">Loading folders…</p>
        )}
      </div>

      <div className="space-y-2 border-t border-line px-3 py-3">
        <form
          className="flex gap-2"
          onSubmit={(event) => {
            event.preventDefault();
            void createFolder();
          }}
        >
          <input
            value={newName}
            onChange={(event) => setNewName(event.target.value)}
            aria-label="New folder name"
            placeholder="New folder name"
            autoComplete="off"
            className={input}
          />
          <button type="submit" disabled={!newName.trim() || creating} className={`${btn.ghost} shrink-0`}>
            {creating ? <Spinner /> : <Icon name="plus" className="h-3.5 w-3.5" />}
            Create
          </button>
        </form>
        <Messages error={error} />
      </div>

      <footer className="flex flex-wrap items-center justify-between gap-2 border-t border-line bg-shell/60 px-3 py-3">
        <p className="min-w-0 flex-1 basis-40 truncate font-mono text-[11.5px] text-muted" title={current}>
          {current || "Open or create a folder first"}
        </p>
        <div className="flex shrink-0 gap-2">
          <button type="button" onClick={onClose} className={btn.ghost}>
            Cancel
          </button>
          <button
            type="button"
            onClick={() => onSelect(current)}
            disabled={!current || loading}
            className={btn.primary}
          >
            Use this folder
          </button>
        </div>
      </footer>
    </Dialog>
  );
}
