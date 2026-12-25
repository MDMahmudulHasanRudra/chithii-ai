"use client";

import { relativeTime } from "@/lib/api";
import type { WorkspaceChange } from "@/lib/types";
import { Badge, Icon, Spinner } from "@/components/ui";

const kindTone: Record<WorkspaceChange["kind"], "default" | "good" | "warn" | "bad"> = {
  Create: "good",
  Update: "warn",
  ManualUpdate: "warn",
  Delete: "bad",
  Rename: "default",
};

const kindLabel: Record<WorkspaceChange["kind"], string> = {
  Create: "new",
  Update: "edit",
  ManualUpdate: "save",
  Delete: "delete",
  Rename: "move",
};

export default function ChangeLog({
  changes,
  open,
  undoing,
  disabled,
  onToggle,
  onUndo,
}: {
  changes: WorkspaceChange[];
  open: boolean;
  /** Id of the change that is being undone. */
  undoing: string | null;
  disabled: boolean;
  onToggle: () => void;
  onUndo: (id: string) => void;
}) {
  return (
    <div className="shrink-0 border-t border-line">
      <button
        type="button"
        onClick={onToggle}
        aria-expanded={open}
        className="flex w-full items-center justify-between gap-2 px-3 py-2 text-[11px] font-medium uppercase tracking-[0.1em] text-muted transition-colors hover:text-fg"
      >
        <span className="flex items-center gap-1.5">
          <Icon name="history" className="h-3 w-3" />
          Changes · {changes.length}
        </span>
        <Icon
          name="chevron"
          className={`h-3 w-3 transition-transform ${open ? "rotate-90" : ""}`}
        />
      </button>

      {open && (
        <div className="max-h-40 overflow-y-auto border-t border-line/60 px-2 py-1.5">
          {changes.length === 0 && (
            <p className="px-1 py-2 text-[11.5px] text-muted">
              Writes and saves appear here. Undo restores the previous content.
            </p>
          )}

          {changes.map((change) => (
            <div
              key={change.id}
              className="flex items-center gap-2 rounded-md px-1.5 py-1 text-[11px]"
            >
              <Badge tone={change.isUndone ? "default" : kindTone[change.kind]}>
                {kindLabel[change.kind]}
              </Badge>
              <span className="min-w-0 flex-1 truncate font-mono text-[11px] text-fg/90" title={change.path}>
                {change.kind === "Rename" && change.previousPath
                  ? `${change.previousPath} → ${change.path}`
                  : change.path}
              </span>
              {change.isUndone && (
                <span className="shrink-0 text-[11px] text-muted">
                  undone
                </span>
              )}
              <span className="shrink-0 font-mono text-[11px] text-muted">
                {relativeTime(change.createdAt)}
              </span>
              <button
                type="button"
                onClick={() => onUndo(change.id)}
                disabled={disabled || undoing !== null || change.isUndone}
                title={disabled ? "Wait until the agent stops" : "Undo this change"}
                aria-label={`Undo change to ${change.path}`}
                className="grid h-7 w-7 shrink-0 place-items-center rounded border border-line/70 text-muted transition-colors hover:border-accent/40 hover:text-accent disabled:opacity-30"
              >
                {undoing === change.id ? <Spinner className="h-3 w-3" /> : <Icon name="undo" className="h-3 w-3" />}
              </button>
            </div>
          ))}
        </div>
      )}
    </div>
  );
}
