"use client";

import { useEffect, useId, useRef, useState, type ReactNode } from "react";
import { errorText } from "@/components/admin/remote";
import { ErrorNote, Spinner, btn } from "@/components/ui";

/**
 * Modal built on the native dialog element, which traps focus, makes the page behind it inert and
 * sits above every stacking context. Render it only while it is open.
 */
export function Dialog({
  title,
  role = "dialog",
  className = "max-w-md",
  closeOnBackdrop = true,
  onClose,
  children,
}: {
  title: string;
  role?: "dialog" | "alertdialog";
  className?: string;
  closeOnBackdrop?: boolean;
  onClose: () => void;
  children: ReactNode;
}) {
  const ref = useRef<HTMLDialogElement>(null);
  const titleId = useId();

  useEffect(() => {
    const dialog = ref.current;
    if (!dialog) return;

    const opener = document.activeElement;
    dialog.showModal();
    dialog.querySelector<HTMLElement>("[data-autofocus]")?.focus();

    return () => {
      dialog.close();
      if (opener instanceof HTMLElement && opener.isConnected) opener.focus();
    };
  }, []);

  return (
    <dialog
      ref={ref}
      role={role}
      aria-labelledby={titleId}
      onCancel={(event) => {
        event.preventDefault();
        onClose();
      }}
      // The browser may close the dialog on a second Escape without asking.
      onClose={() => {
        if (ref.current && !ref.current.open) onClose();
      }}
      onMouseDown={(event) => {
        if (closeOnBackdrop && event.target === event.currentTarget) onClose();
      }}
      className={`rise m-auto max-h-[calc(100dvh-2rem)] w-[calc(100%-2rem)] overflow-y-auto rounded-card border border-line bg-card p-0 text-fg shadow-2xl backdrop:bg-black/60 ${className}`}
    >
      <div>
        <h2 id={titleId} className="border-b border-line px-4 py-3 text-[14px] font-semibold text-fg">
          {title}
        </h2>
        {children}
      </div>
    </dialog>
  );
}

/** Asks before an action, runs it once, and stays open with the reason when it fails. */
export function ConfirmDialog({
  title,
  children,
  confirmLabel,
  cancelLabel = "Cancel",
  tone = "danger",
  onConfirm,
  alternative,
  onClose,
}: {
  title: string;
  children: ReactNode;
  confirmLabel: string;
  cancelLabel?: string;
  tone?: "danger" | "primary";
  onConfirm: () => Promise<void> | void;
  /** A second way forward, for example "Load the version on disk". */
  alternative?: { label: string; run: () => Promise<void> | void };
  onClose: () => void;
}) {
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const lock = useRef(false);

  async function perform(action: () => Promise<void> | void) {
    if (lock.current) return;
    lock.current = true;
    setBusy(true);
    setError(null);
    try {
      await action();
      onClose();
    } catch (err) {
      setError(errorText(err, "That did not work."));
      setBusy(false);
    } finally {
      lock.current = false;
    }
  }

  return (
    <Dialog title={title} role="alertdialog" onClose={onClose}>
      <div className="space-y-3 px-4 py-3.5 text-[13px] leading-relaxed text-muted">
        {children}
        <div role="alert">
          <ErrorNote message={error} />
        </div>
      </div>
      <div className="flex flex-wrap justify-end gap-2 border-t border-line px-4 py-3">
        <button type="button" data-autofocus className={btn.ghost} onClick={onClose}>
          {cancelLabel}
        </button>
        {alternative && (
          <button
            type="button"
            className={btn.ghost}
            disabled={busy}
            onClick={() => void perform(alternative.run)}
          >
            {alternative.label}
          </button>
        )}
        <button
          type="button"
          className={tone === "danger" ? `${btn.danger} !px-3.5 !py-2 !text-[13px]` : btn.primary}
          disabled={busy}
          onClick={() => void perform(onConfirm)}
        >
          {busy && <Spinner />}
          {confirmLabel}
        </button>
      </div>
    </Dialog>
  );
}
