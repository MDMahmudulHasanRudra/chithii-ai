"use client";

import { useEffect, useState } from "react";
import { api } from "@/lib/api";
import type { AppSettings } from "@/lib/types";
import {
  Card,
  Empty,
  ErrorNote,
  Field,
  Icon,
  Notice,
  PageHeader,
  Spinner,
  btn,
  input,
} from "@/components/ui";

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

  return (
    <div className="space-y-5">
      <PageHeader
        eyebrow="configuration"
        title="Settings"
        description="Runtime flags and generation defaults, persisted in PostgreSQL and read by every request."
      />

      <ErrorNote message={error} />
      <Notice message={notice} />

      {!settings ? (
        <Empty title="Loading settings…" />
      ) : (
        <form onSubmit={save} className="space-y-3">
          <Card title="Runtime" subtitle="Passed to llama-server when a model is loaded">
            <div className="grid gap-4 sm:grid-cols-3">
              <NumberField
                label="Context size"
                hint="Tokens · 256 – 131072"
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
            <p className="mt-3 flex items-start gap-1.5 text-[11.5px] text-muted/65">
              <Icon name="warning" className="mt-px h-3 w-3 shrink-0" />
              These three values only take effect on the next model load.
            </p>
          </Card>

          <Card title="Generation" subtitle="Defaults for new requests — API callers can override per call">
            <div className="grid gap-4 sm:grid-cols-2">
              <NumberField
                label="Temperature"
                hint="0 – 2 · higher is more random"
                step="0.05"
                value={settings.temperature}
                onChange={(v) => update("temperature", v)}
              />
              <NumberField
                label="Max tokens"
                hint="Upper bound per response"
                value={settings.maxTokens}
                onChange={(v) => update("maxTokens", v)}
              />
            </div>

            <div className="mt-4">
              <Field label="System prompt">
                <textarea
                  className={`${input} h-28 resize-none`}
                  value={settings.systemPrompt}
                  onChange={(e) => update("systemPrompt", e.target.value)}
                />
              </Field>
            </div>

            <label className="mt-3 flex cursor-pointer items-start gap-3 rounded-lg border border-line bg-base/40 p-3 transition-colors hover:border-line-strong">
              <input
                type="checkbox"
                className="mt-0.5 h-3.5 w-3.5 accent-[#22c55e]"
                checked={settings.enableThinking}
                onChange={(e) => update("enableThinking", e.target.checked)}
              />
              <span className="min-w-0">
                <span className="block text-[12.5px] font-medium text-fg">Model reasoning channel</span>
                <span className="mt-0.5 block text-[11.5px] leading-relaxed text-muted">
                  Qwen3 emits chain-of-thought separately. Off gives faster, direct answers; on
                  streams reasoning first and may return a short visible answer.
                </span>
              </span>
            </label>
          </Card>

          <div className="flex items-center justify-end gap-2">
            <span className="mr-auto font-mono text-[10.5px] text-muted/55">
              changes are stored immediately on save
            </span>
            <button type="submit" className={btn.primary} disabled={busy}>
              {busy ? <Spinner /> : <Icon name="check" className="h-3.5 w-3.5" />} Save settings
            </button>
          </div>
        </form>
      )}

      <PasswordCard />
    </div>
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
    <Field label={label} hint={hint}>
      <input
        type="number"
        step={step}
        className={`${input} font-mono`}
        value={value}
        onChange={(e) => onChange(Number(e.target.value))}
      />
    </Field>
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
    <Card
      title="Account"
      subtitle="The console keeps the seeded admin credentials until you change them here"
    >
      <form onSubmit={submit} className="space-y-3">
        <div className="grid gap-3 sm:grid-cols-2">
          <Field label="Current password">
            <input
              className={input}
              type="password"
              value={current}
              onChange={(e) => setCurrent(e.target.value)}
              autoComplete="current-password"
              required
            />
          </Field>
          <Field label="New password" hint="Minimum 4 characters">
            <input
              className={input}
              type="password"
              value={next}
              onChange={(e) => setNext(e.target.value)}
              autoComplete="new-password"
              minLength={4}
              required
            />
          </Field>
        </div>

        <ErrorNote message={error} />
        {message && <p className="text-[12px] text-accent">{message}</p>}

        <button type="submit" className={btn.ghost} disabled={busy}>
          {busy ? <Spinner /> : <Icon name="keys" className="h-3.5 w-3.5" />} Update password
        </button>
      </form>
    </Card>
  );
}
