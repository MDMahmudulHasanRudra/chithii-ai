"use client";

import Link from "next/link";
import { usePathname, useRouter } from "next/navigation";
import { useEffect, useState } from "react";
import { api } from "@/lib/api";

const nav = [
  { href: "/dashboard", label: "Dashboard", icon: "▦" },
  { href: "/chat", label: "Chat", icon: "◍" },
  { href: "/models", label: "Models", icon: "◈" },
  { href: "/knowledge", label: "Knowledge", icon: "▤" },
  { href: "/keys", label: "API Keys", icon: "⚿" },
  { href: "/usage", label: "Usage", icon: "◷" },
  { href: "/settings", label: "Settings", icon: "⚙" },
];

export default function Shell({ children }: { children: React.ReactNode }) {
  const [user, setUser] = useState<{ username: string; role: string } | null>(null);
  const [checking, setChecking] = useState(true);
  const pathname = usePathname();
  const router = useRouter();

  useEffect(() => {
    api<{ username: string; role: string }>("/api/auth/me")
      .then(setUser)
      .catch(() => router.replace("/login"))
      .finally(() => setChecking(false));
  }, [router]);

  async function logout() {
    await api("/api/auth/logout", { method: "POST" }).catch(() => undefined);
    router.replace("/login");
  }

  if (checking) {
    return (
      <div className="flex h-dvh items-center justify-center text-sm text-zinc-500">
        Loading workspace…
      </div>
    );
  }

  return (
    <div className="flex min-h-dvh">
      <aside className="sticky top-0 hidden h-dvh w-60 shrink-0 flex-col border-r border-white/[0.06] bg-[#0a0b0e] px-3 py-5 md:flex">
        <Link href="/dashboard" className="mb-7 flex items-center gap-2.5 px-2">
          <span className="grid h-8 w-8 place-items-center rounded-lg bg-gradient-to-br from-indigo-500 to-violet-600 text-sm font-bold text-white">
            R
          </span>
          <span>
            <span className="block text-sm font-semibold leading-tight text-zinc-100">Rudra AI</span>
            <span className="block text-[11px] leading-tight text-zinc-500">local inference</span>
          </span>
        </Link>

        <nav className="flex flex-1 flex-col gap-0.5">
          {nav.map((item) => {
            const active = pathname === item.href || pathname.startsWith(`${item.href}/`);
            return (
              <Link
                key={item.href}
                href={item.href}
                className={`flex items-center gap-2.5 rounded-lg px-2.5 py-2 text-sm transition ${
                  active
                    ? "bg-white/[0.07] text-white"
                    : "text-zinc-400 hover:bg-white/[0.04] hover:text-zinc-200"
                }`}
              >
                <span className="w-4 text-center text-xs opacity-70">{item.icon}</span>
                {item.label}
              </Link>
            );
          })}
        </nav>

        <div className="mt-4 border-t border-white/[0.06] pt-3">
          <div className="px-2.5 pb-2">
            <p className="text-xs font-medium text-zinc-300">{user?.username}</p>
            <p className="text-[11px] text-zinc-600">{user?.role}</p>
          </div>
          <button
            onClick={logout}
            className="w-full rounded-lg px-2.5 py-2 text-left text-sm text-zinc-500 transition hover:bg-white/[0.04] hover:text-zinc-200"
          >
            Sign out
          </button>
        </div>
      </aside>

      <div className="flex min-w-0 flex-1 flex-col">
        <header className="flex items-center justify-between gap-3 border-b border-white/[0.06] px-4 py-3 md:hidden">
          <span className="text-sm font-semibold">Rudra AI</span>
          <nav className="flex gap-1 overflow-x-auto text-xs">
            {nav.map((item) => (
              <Link
                key={item.href}
                href={item.href}
                className={`whitespace-nowrap rounded-md px-2 py-1 ${
                  pathname.startsWith(item.href) ? "bg-white/10 text-white" : "text-zinc-400"
                }`}
              >
                {item.label}
              </Link>
            ))}
          </nav>
        </header>

        <main className="mx-auto w-full max-w-6xl flex-1 px-4 py-6 md:px-8 md:py-8">{children}</main>
      </div>
    </div>
  );
}
