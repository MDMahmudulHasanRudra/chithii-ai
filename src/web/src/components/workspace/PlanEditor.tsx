"use client";

import { useState } from "react";
import type { WorkspacePlanItem } from "@/lib/types";
import { field } from "@/components/admin/FormField";
import { planErrors } from "@/components/admin/validation";
import { Icon, Spinner, btn } from "@/components/ui";

/** Lets the user check and change the planned files before the agent writes them. */
export default function PlanEditor({
  plan,
  approving,
  stopping,
  onApprove,
  onDiscard,
}: {
  plan: WorkspacePlanItem[];
  approving: boolean;
  stopping: boolean;
  onApprove: (files: WorkspacePlanItem[]) => void;
  onDiscard: () => void;
}) {
  const [files, setFiles] = useState(plan);
  const errors = planErrors(files);
  const problems = errors.filter(Boolean).length;
  const locked = approving || stopping;

  function change(index: number, patch: Partial<WorkspacePlanItem>) {
    setFiles((current) => current.map((item, i) => (i === index ? { ...item, ...patch } : item)));
  }

  return (
    <div className="space-y-3 rounded-lg border border-accent/35 bg-accent/[0.06] p-3">
      <div>
        <h3 className="text-[12.5px] font-semibold text-fg">Check the plan</h3>
        <p className="mt-0.5 text-[12px] leading-relaxed text-muted">
          The agent writes these files in this order. Change, remove or add files, then approve.
        </p>
      </div>

      <ol className="space-y-3">
        {files.map((file, index) => (
          <li key={index} className="space-y-1">
            <div className="flex items-center gap-1">
              <input
                value={file.path}
                onChange={(event) => change(index, { path: event.target.value })}
                aria-label={`Path of file ${index + 1}`}
                aria-invalid={errors[index] ? true : undefined}
                aria-describedby={errors[index] ? `plan-error-${index}` : undefined}
                placeholder="src/index.html"
                disabled={locked}
                autoComplete="off"
                autoCapitalize="none"
                spellCheck={false}
                className={`${field} min-w-0 flex-1 !px-2 !py-1.5 font-mono !text-[12px]`}
              />
              <button
                type="button"
                aria-label={`Remove ${file.path || `file ${index + 1}`}`}
                disabled={locked}
                onClick={() => setFiles((current) => current.filter((_, i) => i !== index))}
                className="grid h-8 w-8 shrink-0 place-items-center rounded-md text-muted transition-colors hover:text-danger disabled:opacity-40"
              >
                <Icon name="close" className="h-3.5 w-3.5" />
              </button>
            </div>
            <input
              value={file.purpose}
              onChange={(event) => change(index, { purpose: event.target.value })}
              aria-label={`Purpose of file ${index + 1}`}
              placeholder="What this file is for (optional)"
              disabled={locked}
              autoComplete="off"
              className={`${field} !px-2 !py-1.5 !text-[12px]`}
            />
            {errors[index] && (
              <p id={`plan-error-${index}`} className="text-[11.5px] text-danger">
                {errors[index]}
              </p>
            )}
          </li>
        ))}
      </ol>

      <button
        type="button"
        disabled={locked}
        onClick={() => setFiles((current) => [...current, { path: "", purpose: "" }])}
        className={`${btn.ghost} w-full`}
      >
        <Icon name="plus" className="h-3.5 w-3.5" />
        Add a file
      </button>

      <p role="status" className={files.length === 0 || problems ? "text-[12px] text-warn" : "sr-only"}>
        {files.length === 0
          ? "The plan needs at least one file."
          : problems > 0 && `Fix ${problems} ${problems === 1 ? "path" : "paths"} before you approve.`}
      </p>

      <div className="flex gap-2">
        <button
          type="button"
          onClick={() =>
            onApprove(files.map((file) => ({ path: file.path.trim(), purpose: file.purpose.trim() })))
          }
          disabled={locked || files.length === 0 || problems > 0}
          className={`${btn.primary} flex-1`}
        >
          {approving ? <Spinner /> : <Icon name="play" className="h-3.5 w-3.5" />}
          {approving ? "Starting…" : "Approve and build"}
        </button>
        <button type="button" onClick={onDiscard} disabled={locked} className={btn.danger}>
          {stopping ? "Discarding…" : "Discard"}
        </button>
      </div>
    </div>
  );
}
