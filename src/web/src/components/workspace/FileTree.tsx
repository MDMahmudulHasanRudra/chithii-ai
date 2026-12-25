"use client";

import type { WorkspaceEntry } from "@/lib/types";
import { Icon, Spinner } from "@/components/ui";

export default function FileTree({
  project,
  tree,
  expanded,
  activePath,
  dirty,
  loading,
  failed,
  onToggle,
  onOpen,
  onRetry,
}: {
  project: string;
  tree: Record<string, WorkspaceEntry[]>;
  expanded: Set<string>;
  activePath: string | null;
  dirty: Set<string>;
  loading: Set<string>;
  failed: Set<string>;
  onToggle: (path: string) => void;
  onOpen: (path: string) => void;
  onRetry: (directory: string) => void;
}) {
  function rows(directory: string, depth: number) {
    const entries = tree[directory];

    if (!entries) {
      return (
        <p
          className="flex items-center gap-1.5 py-1 text-[11.5px] text-muted"
          style={{ paddingLeft: `${10 + depth * 12}px` }}
        >
          {failed.has(directory) && !loading.has(directory) ? (
            <>
              Could not load.
              <button
                type="button"
                onClick={() => onRetry(directory)}
                className="font-medium text-accent underline underline-offset-2"
              >
                Try again
              </button>
            </>
          ) : (
            <>
              <Spinner className="h-3 w-3" /> Loading…
            </>
          )}
        </p>
      );
    }

    if (entries.length === 0) {
      return (
        <p
          className="py-1 text-[11.5px] text-muted"
          style={{ paddingLeft: `${10 + depth * 12}px` }}
        >
          Empty folder
        </p>
      );
    }

    return entries.map((entry) => {
      const isOpen = expanded.has(entry.path);
      const isActive = activePath === entry.path;

      return (
        <div key={entry.path}>
          <button
            type="button"
            onClick={() => (entry.isDirectory ? onToggle(entry.path) : onOpen(entry.path))}
            title={entry.path}
            aria-expanded={entry.isDirectory ? isOpen : undefined}
            aria-current={isActive ? "true" : undefined}
            style={{ paddingLeft: `${6 + depth * 12}px` }}
            className={`group flex w-full items-center gap-1.5 rounded-md py-1.5 pr-2 text-left text-[12px] xl:py-1 transition-colors ${
              isActive
                ? "bg-raised text-fg"
                : "text-muted hover:bg-raised/50 hover:text-fg"
            }`}
          >
            {entry.isDirectory ? (
              <Icon
                name="chevron"
                className={`h-3 w-3 shrink-0 text-muted transition-transform ${isOpen ? "rotate-90" : ""}`}
              />
            ) : (
              <span className="w-3 shrink-0" />
            )}
            <Icon
              name={entry.isDirectory ? "folder" : "file"}
              className={`h-3.5 w-3.5 shrink-0 ${isActive ? "text-accent" : "text-muted"}`}
            />
            <span className="truncate">{entry.name}</span>
            {dirty.has(entry.path) && (
              <span className="ml-auto h-1.5 w-1.5 shrink-0 rounded-full bg-accent">
                <span className="sr-only">, not saved</span>
              </span>
            )}
          </button>

          {entry.isDirectory && isOpen && rows(entry.path, depth + 1)}
        </div>
      );
    });
  }

  return <div className="min-h-0 flex-1 overflow-y-auto px-1.5 py-1.5">{rows(project, 0)}</div>;
}
