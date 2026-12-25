"use client";

import { useId, type ReactNode } from "react";
import { input } from "@/components/ui";

/** Text input style that turns red while aria-invalid is set. */
export const field = `${input} aria-invalid:border-danger/70`;

export type ControlProps = { id: string; "aria-describedby"?: string; "aria-invalid"?: true };

/** A label, a control and one line below it: the hint, or the problem to fix. */
export function FormField({
  label,
  hint,
  error,
  children,
}: {
  label: string;
  hint?: ReactNode;
  error?: string | null;
  children: (props: ControlProps) => ReactNode;
}) {
  const id = useId();
  const note = error ?? hint;

  return (
    <div>
      <label htmlFor={id} className="mb-1.5 block text-[12px] font-medium text-fg/90">
        {label}
      </label>
      {children({
        id,
        "aria-describedby": note ? `${id}-note` : undefined,
        "aria-invalid": error ? true : undefined,
      })}
      {note && (
        <p
          id={`${id}-note`}
          className={`mt-1 text-[11.5px] leading-snug ${error ? "text-danger" : "text-muted"}`}
        >
          {note}
        </p>
      )}
    </div>
  );
}

/** Moves focus to the first field with a problem. Call it after a refused submit. */
export function focusFirstError(form: HTMLElement) {
  requestAnimationFrame(() => form.querySelector<HTMLElement>('[aria-invalid="true"]')?.focus());
}
