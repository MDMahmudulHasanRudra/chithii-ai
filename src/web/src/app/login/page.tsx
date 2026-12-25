"use client";

import { useRouter } from "next/navigation";
import { useRef, useState } from "react";
import { ApiError, api, errorText } from "@/lib/api";
import { ErrorNote, Icon, btn, input } from "@/components/ui";

const stack = [
  ["runtime", ".NET 10 · ASP.NET Core"],
  ["inference", "llama.cpp (C++)"],
  ["console", "Next.js 16 · React 19"],
  ["storage", "PostgreSQL 17"],
];

export default function LoginPage() {
  const router = useRouter();
  const [username, setUsername] = useState("");
  const [password, setPassword] = useState("");
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const sending = useRef(false);
  const passwordRef = useRef<HTMLInputElement>(null);

  async function submit(event: React.FormEvent) {
    event.preventDefault();
    // State arrives with the next render, which is too late for a fast double press.
    if (sending.current) return;
    sending.current = true;
    setBusy(true);
    setError(null);

    try {
      await api("/api/auth/login", { method: "POST", json: { username, password } });
      router.replace("/dashboard");
    } catch (err) {
      const tooMany = err instanceof ApiError && err.status === 429;
      setError(
        tooMany
          ? "Too many sign-in attempts. Wait a minute, then try again."
          : errorText(err, "Sign-in failed. Try again.")
      );
      sending.current = false;
      setBusy(false);
      passwordRef.current?.select();
    }
  }

  return (
    <main className="relative grid min-h-dvh lg:grid-cols-[1.1fr_1fr]">
      <title>Sign in · Rudra AI</title>
      <div className="pointer-events-none absolute inset-0 bg-grid" aria-hidden="true" />
      <div
        className="pointer-events-none absolute -top-56 left-[10%] h-[26rem] w-[34rem] rounded-full bg-accent/[0.07] blur-[120px]"
        aria-hidden="true"
      />

      <section className="relative hidden flex-col justify-between border-r border-line px-10 py-9 lg:flex xl:px-14">
        <div className="flex items-center gap-2.5">
          <span className="grid h-9 w-9 place-items-center rounded-lg border border-accent/30 bg-accent/10 font-mono text-[16px] font-semibold text-accent">
            R
          </span>
          <div>
            <p className="text-[14px] font-semibold leading-tight text-fg">Rudra AI</p>
            <p className="font-mono text-[10px] uppercase tracking-[0.16em] text-muted">
              self-hosted platform
            </p>
          </div>
        </div>

        <div className="max-w-lg">
          <p className="mb-3 inline-flex items-center gap-2 rounded-md border border-line bg-card px-2 py-1 font-mono text-[10.5px] uppercase tracking-[0.14em] text-muted">
            <span className="h-1.5 w-1.5 rounded-full bg-accent pulse-dot" />
            running locally
          </p>
          <p className="text-[34px] font-semibold leading-[1.12] tracking-tight text-fg">
            Your models.
            <br />
            Your hardware.
            <br />
            <span className="text-accent">Your data.</span>
          </p>
          <p className="mt-4 max-w-md text-[13.5px] leading-relaxed text-muted">
            An inference console built around llama.cpp — no vendor account, no metered tokens, no
            request ever leaving the host.
          </p>

          <dl className="mt-8 grid gap-px overflow-hidden rounded-lg border border-line bg-line">
            {stack.map(([key, value]) => (
              <div
                key={key}
                className="flex items-baseline justify-between gap-4 bg-card px-3.5 py-2.5"
              >
                <dt className="font-mono text-[10px] uppercase tracking-[0.16em] text-muted">
                  {key}
                </dt>
                <dd className="font-mono text-[11.5px] text-fg/85">{value}</dd>
              </div>
            ))}
          </dl>
        </div>

        <p className="font-mono text-[10.5px] text-muted">
          v1.0 · docker compose · port 3000
        </p>
      </section>

      <section className="relative flex items-center justify-center px-5 py-10 sm:px-8">
        <div className="w-full max-w-[22rem]">
          <div className="mb-7 flex items-center gap-2.5 lg:hidden">
            <span className="grid h-8 w-8 place-items-center rounded-lg border border-accent/30 bg-accent/10 font-mono text-[15px] font-semibold text-accent">
              R
            </span>
            <span className="text-[14px] font-semibold text-fg">Rudra AI</span>
          </div>

          <h1 className="text-[19px] font-semibold tracking-tight text-fg">Sign in</h1>
          <p className="mt-1 text-[12.5px] text-muted">
            Console access for this inference instance.
          </p>

          <form onSubmit={submit} className="mt-6 space-y-3.5">
            <label className="block">
              <span className="mb-1.5 block text-[11.5px] font-medium text-muted">Username</span>
              <input
                className={input}
                value={username}
                onChange={(e) => setUsername(e.target.value)}
                name="username"
                autoComplete="username"
                autoCapitalize="none"
                autoCorrect="off"
                spellCheck={false}
                aria-invalid={error !== null}
                autoFocus
                required
              />
            </label>

            <label className="block">
              <span className="mb-1.5 block text-[11.5px] font-medium text-muted">Password</span>
              <input
                ref={passwordRef}
                className={input}
                type="password"
                name="password"
                value={password}
                onChange={(e) => setPassword(e.target.value)}
                autoComplete="current-password"
                aria-invalid={error !== null}
                required
              />
            </label>

            {/* ErrorNote is a live region (role="alert"). */}
            <ErrorNote message={error} />

            <button type="submit" disabled={busy} className={`${btn.primary} w-full py-2.5`}>
              {busy ? "Signing in…" : "Sign in"}
              {!busy && <Icon name="arrow" className="h-3.5 w-3.5" />}
            </button>
          </form>

          <div className="mt-5 flex items-start gap-2 rounded-lg border border-line bg-card/60 px-3 py-2.5">
            <Icon name="keys" className="mt-px h-3.5 w-3.5 shrink-0 text-muted" />
            <p className="text-[11.5px] leading-relaxed text-muted">
              First time here? The README explains how to get the first password. Change it in
              Settings after you sign in.
            </p>
          </div>
        </div>
      </section>
    </main>
  );
}
