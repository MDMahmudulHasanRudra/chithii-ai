"use client";

import { useEffect, useRef, type ReactNode } from "react";

/**
 * Side panel for phones. A modal <dialog> keeps the focus inside, closes on Escape, blocks the
 * page behind it and gives the focus back to the button that opened it.
 */
export function SessionDrawer({
  open,
  onClose,
  children,
}: {
  open: boolean;
  onClose: () => void;
  children: ReactNode;
}) {
  const ref = useRef<HTMLDialogElement>(null);

  useEffect(() => {
    const dialog = ref.current;
    if (!dialog) return;
    if (open && !dialog.open) dialog.showModal();
    if (!open && dialog.open) dialog.close();
  }, [open]);

  // From the `md` breakpoint the list is always visible. A hidden modal would block the page.
  useEffect(() => {
    const wide = window.matchMedia("(min-width: 48rem)");
    const onChange = () => {
      if (wide.matches) onClose();
    };
    wide.addEventListener("change", onChange);
    return () => wide.removeEventListener("change", onChange);
  }, [onClose]);

  return (
    <dialog
      ref={ref}
      className="drawer"
      aria-label="Chats"
      onClose={onClose}
      onClick={(event) => {
        // The content fills the dialog, so a click on the dialog itself is on the backdrop.
        if (event.target === event.currentTarget) onClose();
      }}
    >
      {open && children}
    </dialog>
  );
}
