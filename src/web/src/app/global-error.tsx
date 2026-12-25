"use client";

import { useEffect } from "react";
import "./globals.css";
import { btn } from "@/components/ui";

/** Replaces the whole document when the root layout or the shell itself crashes. */
export default function GlobalError({ error, retry }: { error: unknown; retry: () => void }) {
  useEffect(() => {
    console.error(error);
  }, [error]);

  return (
    <html lang="en" className="h-full antialiased">
      <body className="min-h-full bg-base text-fg">
        <title>Something went wrong · Rudra AI</title>
        <main
          role="alert"
          className="flex min-h-dvh flex-col items-center justify-center gap-2 px-6 text-center"
        >
          <h1 className="text-[19px] font-semibold tracking-tight text-fg">Rudra AI stopped working</h1>
          <p className="max-w-sm text-[13px] text-muted">
            Try again. If it keeps happening, reload the page and check the server log.
          </p>
          <button type="button" className={`${btn.primary} mt-3`} onClick={() => retry()}>
            Try again
          </button>
        </main>
      </body>
    </html>
  );
}
