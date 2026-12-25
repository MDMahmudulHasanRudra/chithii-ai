"use client";

import { useCallback, useEffect, useState } from "react";
import { api } from "@/lib/api";
import type { WorkspaceEntry, WorkspaceRootInfo } from "@/lib/types";
import { ErrorNote, Icon, Spinner, btn, input } from "@/components/ui";

export default function FolderPicker({
  open,
  root,
  initialPath,
  onClose,
  onSelect,
}: {
  open: boolean;
  root: WorkspaceRootInfo | null;
  initialPath: string;
  onClose: () => void;
  onSelect: (path: string) => void;
}) {
  const [current, setCurrent] = useState("");
  const [directories, setDirectories] = useState<WorkspaceEntry[]>([]);
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [newName, setNewName] = useState("");
  const [creating, setCreating] = useState(false);

  const browse = useCallback(async (path: string) => {
    setLoading(true);
    setError(null);
    try {
      const entries = await api<WorkspaceEntry[]>(
        `/api/workspace/browse?path=${encodeURIComponent(path)}`
      );
      setCurrent(path);
      setDirectories(entries);
    } catch (err) {
      setError(err instanceof Error ? err.message : "Could not open that folder.");
    } finally {
      setLoading(false);
    }
  }, []);

  useEffect(() => {
    if (!open) return;
    let alive = true;
    api<WorkspaceEntry[]>(`/api/workspace/browse?path=${encodeURIComponent(initialPath)}`)
      .then((entries) => {
        if (!alive) return;
        setCurrent(initialPath);
        setDirectories(entries);
        setError(null);
        setNewName("");
      })
      .catch((err) => {
        if (!alive) return;
        setError(err instanceof Error ? err.message : "Could not open that folder.");
      })
      .finally(() => {
        if (alive) setLoading(false);
      });
    return () => {
      alive = false;
    };
  }, [open, initialPath]);

  if (!open) return null;

  const parts = current ? current.split("/") : [];

  async function createFolder() {
    const name = newName.trim();
    if (!name) return;

    setCreating(true);
    setError(null);
    try {
      const path = current ? `${current}/${name}` : name;
      await api("/api/workspace/folders", { method: "POST", json: { path } });
      setNewName("");
      await browse(path);
    } catch (err) {
      setError(err instanceof Error ? err.message : "Could not create the folder.");
    } finally {
      setCreating(false);
    }
  }

  return (
    <div
      className="fixed inset-0 z-50 flex items-center justify-center bg-base/80 p-4 backdrop-blur-sm"
      role="dialog"
      aria-modal="true"
      aria-label="Choose a project folder"
      onMouseDown={(event) => {
        if (event.target === event.currentTarget) onClose();
      }}
    >
      <div className="rise w-full max-w-lg overflow-hidden rounded-card border border-line bg-card shadow-2xl">
        <header className="flex items-start justify-between gap-3 border-b border-line px-4 py-3">
          <div className="min-w-0">
            <h2 className="text-[14px] font-semibold text-fg">Choose a project folder</h2>
            <p className="mt-0.5 truncate font-mono text-[10.5px] text-muted" title={root?.displayRoot}>
              {root?.displayRoot ?? "Workspace"}
            </p>
          </div>
          <button
            type="button"
            onClick={onClose}
            aria-label="Close"
            className="grid h-7 w-7 shrink-0 place-items-center rounded-md border border-line text-muted transition-colors hover:text-fg"
          >
            <Icon name="close" className="h-3.5 w-3.5" />
          </button>
        </header>

        <div className="flex flex-wrap items-center gap-1 border-b border-line px-3 py-2 font-mono text-[11px]">
          <button
            type="button"
            onClick={() => void browse("")}
            className="rounded px-1.5 py-0.5 text-muted transition-colors hover:bg-raised hover:text-fg"
          >
            workspace
          </button>
          {parts.map((part, index) => (
            <span key={`${part}-${index}`} className="flex items-center gap-1">
              <span className="text-muted/50">/</span>
              <button
                type="button"
                onClick={() => void browse(parts.slice(0, index + 1).join("/"))}
                className="rounded px-1.5 py-0.5 text-muted transition-colors hover:bg-raised hover:text-fg"
              >
                {part}
              </button>
            </span>
          ))}
        </div>

        <div className="max-h-72 min-h-40 overflow-y-auto px-2 py-2">
          {loading && (
            <p className="flex items-center gap-2 px-2 py-3 text-[12px] text-muted">
              <Spinner className="h-3.5 w-3.5" /> Loading folders…
            </p>
          )}

          {!loading && current && (
            <button
              type="button"
              onClick={() => void browse(parts.slice(0, -1).join("/"))}
              className="flex w-full items-center gap-2 rounded-md px-2 py-1.5 text-left text-[12px] text-muted transition-colors hover:bg-raised hover:text-fg"
            >
              <Icon name="folder" className="h-3.5 w-3.5" />
              ..
            </button>
          )}

          {!loading &&
            directories.map((entry) => (
              <button
                key={entry.path}
                type="button"
                onClick={() => void browse(entry.path)}
                className="flex w-full items-center gap-2 rounded-md px-2 py-1.5 text-left text-[12px] text-muted transition-colors hover:bg-raised hover:text-fg"
              >
                <Icon name="folder" className="h-3.5 w-3.5 text-accent/70" />
                <span className="truncate">{entry.name}</span>
              </button>
            ))}

          {!loading && directories.length === 0 && (
            <p className="px-2 py-6 text-center text-[12px] text-muted/70">
              No folders here. Create one below.
            </p>
          )}
        </div>

        <div className="space-y-2 border-t border-line px-3 py-3">
          <div className="flex gap-2">
            <input
              value={newName}
              onChange={(event) => setNewName(event.target.value)}
              onKeyDown={(event) => {
                if (event.key === "Enter") void createFolder();
              }}
              placeholder="New folder name"
              className={`${input} h-8 py-1`}
            />
            <button
              type="button"
              onClick={() => void createFolder()}
              disabled={!newName.trim() || creating}
              className={`${btn.ghost} shrink-0 px-3 py-1.5`}
            >
              {creating ? <Spinner /> : <Icon name="plus" className="h-3.5 w-3.5" />}
              Create
            </button>
          </div>

          <ErrorNote message={error} />

          {root && (!root.exists || !root.writable) && (
            <p className="rounded-md border border-warn/30 bg-warn/[0.08] px-2.5 py-2 text-[11.5px] text-warn">
              {!root.exists
                ? "The workspace folder is not mounted. Create it and restart the stack."
                : "The workspace folder is not writable by the backend."}
            </p>
          )}
        </div>

        <footer className="flex items-center justify-between gap-2 border-t border-line bg-shell/60 px-3 py-3">
          <p className="min-w-0 truncate font-mono text-[10.5px] text-muted">
            {current || "Select a folder to begin"}
          </p>
          <div className="flex shrink-0 gap-2">
            <button type="button" onClick={onClose} className={btn.ghost}>
              Cancel
            </button>
            <button
              type="button"
              onClick={() => onSelect(current)}
              disabled={!current}
              className={btn.primary}
              title={current ? "" : "Open a subfolder first"}
            >
              <Icon name="folder" className="h-3.5 w-3.5" />
              Use this folder
            </button>
          </div>
        </footer>
      </div>
    </div>
  );
}
