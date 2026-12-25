"use client";

import Link from "next/link";
import { usePathname, useRouter } from "next/navigation";
import { useEffect, useState } from "react";
import { api } from "@/lib/api";
import type { InferenceStatus } from "@/lib/types";
import { Icon, type IconName } from "@/components/ui";

const groups: { label: string; items: { href: string; label: string; icon: IconName }[] }[] = [
  {
    label: "Workspace",
    items: [
      { href: "/dashboard", label: "Dashboard", icon: "dashboard" },
      { href: "/chat", label: "Chat", icon: "chat" },
      { href: "/workspace", label: "Workspace", icon: "code" },
      { href: "/models", label: "Models", icon: "models" },
      { href: "/knowledge", label: "Knowledge", icon: "knowledge" },
    ],
  },
  {
    label: "Operations",
    items: [
      { href: "/keys", label: "API keys", icon: "keys" },
      { href: "/usage", label: "Usage", icon: "usage" },
      { href: "/settings", label: "Settings", icon: "settings" },
    ],
  },
];

const flat = groups.flatMap((group) => group.items);

export default function Shell({ children }: { children: React.ReactNode }) {
  const [user, setUser] = useState<{ username: string; role: string } | null>(null);
  const [checking, setChecking] = useState(true);
  const [status, setStatus] = useState<InferenceStatus | null>(null);
  const pathname = usePathname();
  const router = useRouter();

  useEffect(() => {
    api<{ username: string; role: string }>("/api/auth/me")
      .then(setUser)
      .catch(() => router.replace("/login"))
      .finally(() => setChecking(false));
  }, [router]);

  useEffect(() => {
    let alive = true;

    const load = () =>
      api<{ status: InferenceStatus }>("/api/models/status")
        .then((result) => alive && setStatus(result.status))
        .catch(() => undefined);

    load();
    const timer = setInterval(load, 15000);
    return () => {
      alive = false;
      clearInterval(timer);
    };
  }, []);

  async function logout() {
    await api("/api/auth/logout", { method: "POST" }).catch(() => undefined);
    router.replace("/login");
  }

  if (checking) {
    return (
      <div className="flex h-dvh items-center justify-center gap-2.5 text-[13px] text-muted">
        <span className="h-1.5 w-1.5 rounded-full bg-accent pulse-dot" />
        Loading workspace…
      </div>
    );
  }

  const running = status?.running ?? false;
  const visibleItems = flat.filter((item) => item.href !== "/workspace" || user?.role === "Admin");

  return (
    <div className="flex min-h-dvh bg-base">
      <aside className="sticky top-0 hidden h-dvh w-[15.5rem] shrink-0 flex-col border-r border-line bg-shell md:flex">
        <Link
          href="/dashboard"
          className="flex items-center gap-2.5 border-b border-line px-4 py-3.5 transition-colors hover:bg-raised/40"
        >
          <span className="grid h-8 w-8 shrink-0 place-items-center rounded-lg border border-accent/30 bg-accent/10 font-mono text-[15px] font-semibold text-accent">
            R
          </span>
          <span className="min-w-0">
            <span className="block truncate text-[13.5px] font-semibold leading-tight text-fg">
              Rudra AI
            </span>
            <span className="block truncate font-mono text-[10px] uppercase tracking-[0.14em] text-muted">
              local inference
            </span>
          </span>
        </Link>

        <nav className="flex-1 overflow-y-auto px-2.5 py-4">
          {groups.map((group) => (
            <div key={group.label} className="mb-5 last:mb-0">
              <p className="mb-1.5 px-2 font-mono text-[10px] uppercase tracking-[0.16em] text-muted/70">
                {group.label}
              </p>
              <div className="space-y-0.5">
                {group.items
                  .filter((item) => item.href !== "/workspace" || user?.role === "Admin")
                  .map((item) => {
                  const active = pathname === item.href || pathname.startsWith(`${item.href}/`);
                  return (
                    <Link
                      key={item.href}
                      href={item.href}
                      aria-current={active ? "page" : undefined}
                      className={`relative flex items-center gap-2.5 rounded-md px-2.5 py-[7px] text-[13px] transition-colors duration-150 ${
                        active
                          ? "bg-raised font-medium text-fg"
                          : "text-muted hover:bg-raised/50 hover:text-fg"
                      }`}
                    >
                      {active && (
                        <span className="absolute inset-y-1.5 left-0 w-[2px] rounded-full bg-accent" />
                      )}
                      <Icon
                        name={item.icon}
                        className={`h-[15px] w-[15px] shrink-0 ${active ? "text-accent" : ""}`}
                      />
                      {item.label}
                    </Link>
                  );
                })}
              </div>
            </div>
          ))}
        </nav>

        <div className="border-t border-line p-3">
          <div className="mb-3 rounded-lg border border-line bg-base/60 px-2.5 py-2">
            <div className="flex items-center gap-2">
              <span
                className={`h-1.5 w-1.5 shrink-0 rounded-full ${
                  running ? "bg-accent pulse-dot" : "bg-warn"
                }`}
              />
              <span className="font-mono text-[10px] uppercase tracking-[0.14em] text-muted">
                {running ? "serving" : "idle"}
              </span>
            </div>
            <p className="mt-1 truncate font-mono text-[11px] text-fg/80" title={status?.modelSlug ?? ""}>
              {status?.modelSlug ?? "no model loaded"}
            </p>
          </div>

          <div className="flex items-center justify-between gap-2 px-1">
            <div className="min-w-0">
              <p className="truncate text-[12px] font-medium text-fg">{user?.username}</p>
              <p className="font-mono text-[10px] uppercase tracking-[0.12em] text-muted">
                {user?.role}
              </p>
            </div>
            <button
              onClick={logout}
              title="Sign out"
              aria-label="Sign out"
              className="grid h-7 w-7 shrink-0 place-items-center rounded-md border border-line text-muted transition-colors hover:border-danger/40 hover:text-danger"
            >
              <Icon name="logout" className="h-3.5 w-3.5" />
            </button>
          </div>
        </div>
      </aside>

      <div className="flex min-w-0 flex-1 flex-col">
        <header className="sticky top-0 z-20 border-b border-line bg-base/95 backdrop-blur md:hidden">
          <div className="flex items-center justify-between gap-3 px-4 py-2.5">
            <Link href="/dashboard" className="flex items-center gap-2">
              <span className="grid h-7 w-7 place-items-center rounded-md border border-accent/30 bg-accent/10 font-mono text-[13px] font-semibold text-accent">
                R
              </span>
              <span className="text-[13px] font-semibold text-fg">Rudra AI</span>
            </Link>
            <div className="flex items-center gap-2">
              <span className="flex items-center gap-1.5 font-mono text-[10px] uppercase tracking-[0.12em] text-muted">
                <span
                  className={`h-1.5 w-1.5 rounded-full ${running ? "bg-accent pulse-dot" : "bg-warn"}`}
                />
                {running ? "live" : "idle"}
              </span>
              <button
                onClick={logout}
                aria-label="Sign out"
                className="grid h-7 w-7 place-items-center rounded-md border border-line text-muted"
              >
                <Icon name="logout" className="h-3.5 w-3.5" />
              </button>
            </div>
          </div>

          <nav className="flex gap-1 overflow-x-auto px-3 pb-2">
            {visibleItems.map((item) => {
              const active = pathname === item.href || pathname.startsWith(`${item.href}/`);
              return (
                <Link
                  key={item.href}
                  href={item.href}
                  aria-current={active ? "page" : undefined}
                  className={`flex shrink-0 items-center gap-1.5 whitespace-nowrap rounded-md px-2 py-1.5 text-[12px] transition-colors ${
                    active
                      ? "bg-raised font-medium text-fg"
                      : "text-muted hover:bg-raised/50 hover:text-fg"
                  }`}
                >
                  <Icon name={item.icon} className={`h-3.5 w-3.5 ${active ? "text-accent" : ""}`} />
                  {item.label}
                </Link>
              );
            })}
          </nav>
        </header>

        <main className="mx-auto w-full max-w-[88rem] flex-1 px-4 py-5 md:px-7 md:py-6">
          <div className="rise">{children}</div>
        </main>
      </div>
    </div>
  );
}
