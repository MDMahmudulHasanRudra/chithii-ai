"use client";

import Link from "next/link";
import { usePathname, useRouter } from "next/navigation";
import { createContext, useCallback, useContext, useEffect, useMemo, useRef, useState } from "react";
import { ApiError, api, errorText, onSignedOut } from "@/lib/api";
import type { InferenceStatus } from "@/lib/types";
import { confirmLeave } from "@/components/admin/useLeaveGuard";
import { ErrorNote, Icon, btn, type IconName } from "@/components/ui";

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

type StatusValue = {
  /** Null until the first answer. */
  status: InferenceStatus | null;
  /** The model can answer now. An older API has no `ready`: running has to be enough. */
  ready: boolean;
  /** Ask again now, for example after a request failed because no model was loaded. */
  refresh: () => void;
};

const StatusContext = createContext<StatusValue>({
  status: null,
  ready: false,
  refresh: () => undefined,
});

/** The model status that the shell keeps up to date, for any page inside it. */
export const useInferenceStatus = () => useContext(StatusContext);

const isReady = (status: InferenceStatus | null) => !!status?.running && (status.ready ?? true);

/** Checks every few seconds until the model is ready, then rarely, and never in a hidden tab. */
function useStatusPolling(): StatusValue {
  const [status, setStatus] = useState<InferenceStatus | null>(null);
  const [round, setRound] = useState(0);

  useEffect(() => {
    let alive = true;
    let busy = false;
    let timer: ReturnType<typeof setTimeout> | undefined;

    async function poll() {
      if (busy || document.hidden) return;
      busy = true;
      clearTimeout(timer);

      const next = await api<{ status: InferenceStatus }>("/api/models/status").then(
        (result) => result.status,
        () => null
      );
      busy = false;
      if (!alive) return;

      if (next) {
        setStatus((prev) => (JSON.stringify(prev) === JSON.stringify(next) ? prev : next));
      }
      timer = setTimeout(poll, isReady(next) ? 15_000 : 3_000);
    }

    poll();
    document.addEventListener("visibilitychange", poll);
    return () => {
      alive = false;
      clearTimeout(timer);
      document.removeEventListener("visibilitychange", poll);
    };
  }, [round]);

  const refresh = useCallback(() => setRound((n) => n + 1), []);
  return useMemo(() => ({ status, ready: isReady(status), refresh }), [status, refresh]);
}

export default function Shell({ children }: { children: React.ReactNode }) {
  const [user, setUser] = useState<{ username: string; role: string } | null>(null);
  const [problem, setProblem] = useState<string | null>(null);
  const [attempt, setAttempt] = useState(0);
  const inference = useStatusPolling();
  const pathname = usePathname();
  const router = useRouter();
  const activeTab = useRef<HTMLAnchorElement>(null);

  useEffect(() => onSignedOut(() => router.replace("/login")), [router]);

  useEffect(() => {
    let alive = true;

    api<{ username: string; role: string }>("/api/auth/me")
      .then((me) => {
        if (alive) setUser(me);
      })
      .catch((error) => {
        if (!alive) return;
        if (error instanceof ApiError && error.status === 401) router.replace("/login");
        else setProblem(errorText(error));
      });

    return () => {
      alive = false;
    };
  }, [router, attempt]);

  // The tab bar on phones scrolls sideways: keep the current page in sight.
  useEffect(() => {
    activeTab.current?.scrollIntoView({ block: "nearest", inline: "center" });
  }, [pathname, user]);

  async function logout() {
    if (!confirmLeave()) return;
    await api("/api/auth/logout", { method: "POST" }).catch(() => undefined);
    router.replace("/login");
  }

  const isActive = (href: string) => pathname === href || pathname.startsWith(`${href}/`);
  const title = <title>{`${flat.find((item) => isActive(item.href))?.label ?? "Console"} · Rudra AI`}</title>;

  if (!user) {
    return (
      <div className="flex h-dvh flex-col items-center justify-center gap-3 px-6 text-[13px] text-muted">
        {title}
        {problem ? (
          <>
            <ErrorNote message={problem} />
            <button
              type="button"
              className={btn.ghost}
              onClick={() => {
                setProblem(null);
                setAttempt((n) => n + 1);
              }}
            >
              <Icon name="refresh" className="h-3.5 w-3.5" />
              Try again
            </button>
          </>
        ) : (
          <p role="status" className="flex items-center gap-2.5">
            <span className="h-1.5 w-1.5 rounded-full bg-accent pulse-dot" />
            Loading workspace…
          </p>
        )}
      </div>
    );
  }

  const { status, ready } = inference;
  const state = ready ? "live" : status?.running ? "loading" : "idle";
  const visibleItems = flat.filter((item) => item.href !== "/workspace" || user.role === "Admin");

  return (
    <div className="flex min-h-dvh bg-base">
      {title}
      <a
        href="#main"
        className={`${btn.primary} fixed left-3 top-3 z-50 -translate-y-20 focus:translate-y-0`}
      >
        Skip to content
      </a>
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

        <nav aria-label="Main" className="flex-1 overflow-y-auto px-2.5 py-4">
          {groups.map((group) => (
            <div key={group.label} className="mb-5 last:mb-0">
              <p className="mb-1.5 px-2 font-mono text-[10px] uppercase tracking-[0.16em] text-muted">
                {group.label}
              </p>
              <div className="space-y-0.5">
                {group.items
                  .filter((item) => item.href !== "/workspace" || user.role === "Admin")
                  .map((item) => {
                  const active = isActive(item.href);
                  return (
                    <Link
                      key={item.href}
                      href={item.href}
                      aria-current={active ? "page" : undefined}
                      className={`relative flex items-center gap-2.5 rounded-md px-2.5 py-[7px] text-[13px] transition-colors duration-150 pointer-coarse:min-h-10 ${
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
                  state === "live" ? "bg-accent" : "bg-warn"
                } ${state === "idle" ? "" : "pulse-dot"}`}
              />
              <span className="font-mono text-[10px] uppercase tracking-[0.14em] text-muted">
                {state === "live" ? "serving" : state}
              </span>
            </div>
            <p className="mt-1 truncate font-mono text-[11px] text-fg/80" title={status?.modelSlug ?? ""}>
              {status?.modelSlug ?? "no model loaded"}
            </p>
          </div>

          <div className="flex items-center justify-between gap-2 px-1">
            <div className="min-w-0">
              <p className="truncate text-[12px] font-medium text-fg">{user.username}</p>
              <p className="font-mono text-[10px] uppercase tracking-[0.12em] text-muted">
                {user.role}
              </p>
            </div>
            <button
              onClick={logout}
              title="Sign out"
              aria-label="Sign out"
              className="grid h-7 w-7 shrink-0 place-items-center rounded-md border border-line text-muted transition-colors hover:border-danger/40 hover:text-danger pointer-coarse:h-10 pointer-coarse:w-10"
            >
              <Icon name="logout" className="h-3.5 w-3.5" />
            </button>
          </div>
        </div>
      </aside>

      <div className="flex min-w-0 flex-1 flex-col">
        <header className="sticky top-0 z-20 border-b border-line bg-base/95 backdrop-blur md:hidden">
          <div className="flex items-center justify-between gap-3 px-4 py-2.5 pointer-coarse:py-1">
            <Link href="/dashboard" className="flex items-center gap-2 pointer-coarse:min-h-10">
              <span className="grid h-7 w-7 place-items-center rounded-md border border-accent/30 bg-accent/10 font-mono text-[13px] font-semibold text-accent">
                R
              </span>
              <span className="text-[13px] font-semibold text-fg">Rudra AI</span>
            </Link>
            <div className="flex items-center gap-2">
              <span className="flex items-center gap-1.5 font-mono text-[10px] uppercase tracking-[0.12em] text-muted">
                <span
                  className={`h-1.5 w-1.5 rounded-full ${state === "live" ? "bg-accent" : "bg-warn"} ${
                    state === "idle" ? "" : "pulse-dot"
                  }`}
                />
                {state}
              </span>
              <button
                onClick={logout}
                aria-label="Sign out"
                className="grid h-7 w-7 place-items-center rounded-md border border-line text-muted pointer-coarse:h-10 pointer-coarse:w-10"
              >
                <Icon name="logout" className="h-3.5 w-3.5" />
              </button>
            </div>
          </div>

          <nav aria-label="Main" className="flex gap-1 overflow-x-auto px-3 pb-2 pointer-coarse:pb-1">
            {visibleItems.map((item) => {
              const active = isActive(item.href);
              return (
                <Link
                  key={item.href}
                  ref={active ? activeTab : undefined}
                  href={item.href}
                  aria-current={active ? "page" : undefined}
                  className={`flex shrink-0 items-center gap-1.5 whitespace-nowrap rounded-md px-2 py-1.5 text-[12px] transition-colors pointer-coarse:min-h-10 pointer-coarse:px-3 ${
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

        <main
          id="main"
          tabIndex={-1}
          className="mx-auto w-full max-w-[88rem] flex-1 px-4 py-5 outline-none md:px-7 md:py-6"
        >
          <div className="rise">
            <StatusContext value={inference}>{children}</StatusContext>
          </div>
        </main>
      </div>
    </div>
  );
}
