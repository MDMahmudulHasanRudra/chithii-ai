"use client";

import { useEffect } from "react";
import { Icon, btn } from "@/components/ui";

/** Shown inside the shell when a page crashes, so the menu keeps working. */
export default function PageError({ error, retry }: { error: unknown; retry: () => void }) {
  useEffect(() => {
    console.error(error);
  }, [error]);

  return (
    <div
      role="alert"
      className="mx-auto flex max-w-md flex-col items-center gap-2 px-4 pt-[18vh] text-center"
    >
      <h1 className="text-[17px] font-semibold tracking-tight text-fg">This page stopped working</h1>
      <p className="text-[13px] text-muted">
        Something went wrong while showing it. Your saved data is not affected.
      </p>
      <button type="button" className={`${btn.primary} mt-3`} onClick={() => retry()}>
        <Icon name="refresh" className="h-3.5 w-3.5" />
        Try again
      </button>
    </div>
  );
}
