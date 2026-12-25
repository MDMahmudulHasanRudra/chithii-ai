import type { Metadata } from "next";
import Link from "next/link";
import { btn } from "@/components/ui";

export const metadata: Metadata = { title: "Page not found · Rudra AI" };

export default function NotFound() {
  return (
    <main className="flex min-h-dvh flex-col items-center justify-center gap-2 px-6 text-center">
      <h1 className="text-[19px] font-semibold tracking-tight text-fg">Page not found</h1>
      <p className="max-w-sm text-[13px] text-muted">
        There is nothing at this address. The link may be old or mistyped.
      </p>
      <Link href="/dashboard" className={`${btn.primary} mt-3`}>
        Go to the dashboard
      </Link>
    </main>
  );
}
