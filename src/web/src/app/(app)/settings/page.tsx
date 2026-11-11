"use client";

import { useEffect, useState } from "react";
import { api } from "@/lib/api";
import type { AppSettings } from "@/lib/types";
import { Card, Empty, ErrorNote, Spinner, btn, input } from "@/components/ui";

export default function SettingsPage() {
  const [settings, setSettings] = useState<AppSettings | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [notice, setNotice] = useState<string | null>(null);

  useEffect(() => {
    api<AppSettings>("/api/settings")
      .then(setSettings)
      .catch((err) => setError(err instanceof Error ? err.message : "Failed to load settings"));
  }, []);

  function update<K extends keyof AppSettings>(key: K, value: AppSettings[K]) {
    setSettings((prev) => (prev ? { ...prev, [key]: value } : prev));
  }

  async function save(event: React.FormEvent) {
    event.preventDefault();
    if (!settings) return;

    setBusy(true);
    setError(null);
    setNotice(null);

    try {
      const saved = await api<AppSettings>("/api/settings", { method: "PUT", json: settings });
      setSettings(saved);
      setNotice("Saved. Context size and GPU layers apply the next time a model is loaded.");
    } catch (err) {
      setError(err instanceof Error ? err.message : "Failed to save");
    } finally {
      setBusy(false);
    }
  }

  if (!settings) {
    return (
      <div className="space-y-6">
        <h1 className="text-lg font-semibold tracking-tight text-zinc-100">Settings</h1>
        <ErrorNote message={error} />
        {!error && <Empty title="Loading…" />}
      </div>
    );
  }

  return (
    <div className="space-y-6">
      <div>
        <h1 className="text-lg font-semibold tracking-tight text-zinc-100">Settings</h1>
        <p className="mt-0.5 text-sm text-zinc-500">Runtime and generation defaults, stored in PostgreSQL.</p>
      </div>

      <ErrorNote message={error} />
      {notice && (
        <p className="rounded-lg border border-emerald-500/25 bg-emerald-500/10 px-3 py-2 text-xs text-emerald-200">
          {notice}
        </p>
      )}

      <form onSubmit={save} className="space-y-4">
        <Card title="Runtime" subtitle="Applied when llama-server starts">
          <div className="grid gap-4 sm:grid-cols-3">
            <NumberField
              label="Context size"
              hint="Tokens (256 – 131072)"
              value={settings.contextSize}
              onChange={(v) => update("contextSize", v)}
            />
            <NumberField
              label="GPU layers"
              hint="99 = offload everything"
              value={settings.gpuLayers}
              onChange={(v) => update("gpuLayers", v)}
            />
            <NumberField
              label="CPU threads"
              hint="Physical cores work best"
              value={settings.threads}
              onChange={(v) => update("threads", v)}
            />
          </div>
        </Card>

        <Card title="Generation" subtitle="Defaults for new requests; callers can override">
          <div className="grid gap-4 sm:grid-cols-2">
            <NumberField
              label="Temperature"
              hint="0 – 2"
              step="0.05"
              value={settings.temperature}
              onChange={(v) => update("temperature", v)}
            />
            <NumberField
              label="Max tokens"
              hint="Per response"
              value={settings.maxTokens}
              onChange={(v) => update("maxTokens", v)}
            />
          </div>

          <label className="mt-4 block">
            <span className="mb-1.5 block text-xs font-medium text-zinc-400">System prompt</span>
            <textarea
              className={`${input} h-28 resize-none`}
              value={settings.systemPrompt}
              onChange={(e) => update("systemPrompt", e.target.value)}
            />
          </label>

          <label className="mt-4 flex cursor-pointer items-start gap-3 rounded-lg border border-white/[0.07] bg-white/[0.02] p-3">
            <input
              type="checkbox"
              className="mt-0.5 h-4 w-4 accent-indigo-500"
              checked={settings.enableThinking}
              onChange={(e) => update("enableThinking", e.target.checked)}
            />
            <span>
              <span className="block text-sm text-zinc-200">Show model reasoning</span>
              <span className="block text-xs text-zinc-500">
                Qwen3 emits chain-of-thought into a separate channel. Off gives faster, direct answers;
                on streams the reasoning first and returns an empty visible answer for very small token budgets.
              </span>
            </span>
          </label>
        </Card>

        <div className="flex justify-end">
          <button type="submit" className={btn.primary} disabled={busy}>
            {busy ? <Spinner /> : null} Save settings
          </button>
        </div>
      </form>

      <PasswordCard />
    </div>
  );
}

function PasswordCard() {
  const [current, setCurrent] = useState("");
  const [next, setNext] = useState("");
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);

  async function submit(event: React.FormEvent) {
    event.preventDefault();
    setBusy(true);
    setError(null);
    setMessage(null);

    try {
      const result = await api<{ message: string }>("/api/auth/password", {
        method: "POST",
        json: { currentPassword: current, newPassword: next },
      });
      setMessage(result.message);
      setCurrent("");
      setNext("");
    } catch (err) {
      setError(err instanceof Error ? err.message : "Failed to change password");
    } finally {
      setBusy(false);
    }
  }

  return (
    <Card title="Account" subtitle="The console still uses the seeded admin credentials until you change them">
      <form onSubmit={submit} className="space-y-3">
        <div className="grid gap-3 sm:grid-cols-2">
          <label className="block">
            <span className="mb-1.5 block text-xs font-medium text-zinc-400">Current password</span>
            <input
              className={input}
              type="password"
              value={current}
              onChange={(e) => setCurrent(e.target.value)}
              autoComplete="current-password"
              required
            />
          </label>
          <label className="block">
            <span className="mb-1.5 block text-xs font-medium text-zinc-400">New password</span>
            <input
              className={input}
              type="password"
              value={next}
              onChange={(e) => setNext(e.target.value)}
              autoComplete="new-password"
              minLength={4}
              required
            />
          </label>
        </div>

        <ErrorNote message={error} />
        {message && <p className="text-xs text-emerald-300">{message}</p>}

        <button type="submit" className={btn.ghost} disabled={busy}>
          {busy ? <Spinner /> : null} Update password
        </button>
      </form>
    </Card>
  );
}

function NumberField({
  label,
  hint,
  value,
  onChange,
  step = "1",
}: {
  label: string;
  hint: string;
  value: number;
  onChange: (value: number) => void;
  step?: string;
}) {
  return (
    <label className="block">
      <span className="mb-1.5 block text-xs font-medium text-zinc-400">{label}</span>
      <input
        type="number"
        step={step}
        className={input}
        value={value}
        onChange={(e) => onChange(Number(e.target.value))}
      />
      <span className="mt-1 block text-[11px] text-zinc-600">{hint}</span>
    </label>
  );
}
