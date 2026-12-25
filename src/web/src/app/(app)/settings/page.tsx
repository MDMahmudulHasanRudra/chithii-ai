"use client";

import Link from "next/link";
import { useRef, useState } from "react";
import { api } from "@/lib/api";
import type { AppSettings } from "@/lib/types";
import { Loading, LoadFailed, Messages, PhaseBadge } from "@/components/admin/feedback";
import { FormField, field, focusFirstError, type ControlProps } from "@/components/admin/FormField";
import { errorText, useRemote } from "@/components/admin/remote";
import { useInference } from "@/components/admin/useInference";
import { useLeaveGuard } from "@/components/admin/useLeaveGuard";
import { SYSTEM_PROMPT_MAX, readForm, toForm, type SettingsForm } from "@/components/admin/validation";
import { Badge, Card, Icon, PageHeader, Spinner, btn } from "@/components/ui";

const loadOnly = ["contextSize", "gpuLayers", "threads"] as const;

const languages: { value: SettingsForm["responseLanguage"]; label: string; hint: string }[] = [
  {
    value: "en",
    label: "English first",
    hint: "Answers in English unless you ask for another language. Best for small models.",
  },
  {
    value: "auto",
    label: "Match the user",
    hint: "Answers in the language of the question. Small models can make more mistakes.",
  },
];

export default function SettingsPage() {
  const { data, error, refresh } = useRemote<AppSettings>("/api/settings", "Could not load the settings.");

  return (
    <div className="space-y-5">
      <PageHeader
        eyebrow="configuration"
        title="Settings"
        description="How the model runs and how it answers."
      />

      {data ? (
        <SettingsCards initial={data} />
      ) : error ? (
        <LoadFailed message={error} onRetry={refresh} />
      ) : (
        <Loading label="Loading settings…" />
      )}

      <PasswordCard />
    </div>
  );
}

function SettingsCards({ initial }: { initial: AppSettings }) {
  const [saved, setSaved] = useState(initial);
  const [form, setForm] = useState<SettingsForm>(() => toForm(initial));
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
  // Counts saves the running model does not use yet; 0 hides the reload card.
  const [pendingReload, setPendingReload] = useState(0);
  const lock = useRef(false);

  const { settings, errors } = readForm(form);
  const savedForm = toForm(saved);
  const dirty = (Object.keys(savedForm) as (keyof SettingsForm)[]).some((key) => savedForm[key] !== form[key]);
  useLeaveGuard(dirty, "Your settings are not saved. Leave this page and lose the changes?");

  function update<K extends keyof SettingsForm>(key: K, value: SettingsForm[K]) {
    setForm((current) => ({ ...current, [key]: value }));
    setNotice(null);
  }

  async function save(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (lock.current) return;
    setError(null);
    setNotice(null);

    if (!settings) {
      setError("Not saved. Fix the fields marked in red first.");
      focusFirstError(event.currentTarget);
      return;
    }

    lock.current = true;
    setBusy(true);
    try {
      const result = await api<AppSettings>("/api/settings", { method: "PUT", json: settings });
      if (loadOnly.some((key) => result[key] !== saved[key])) setPendingReload((count) => count + 1);
      setSaved(result);
      setForm(toForm(result));
      setNotice("Settings saved.");
    } catch (err) {
      setError(errorText(err, "Could not save the settings."));
    } finally {
      lock.current = false;
      setBusy(false);
    }
  }

  const numberInput = (
    props: ControlProps,
    key: "contextSize" | "gpuLayers" | "threads" | "temperature" | "maxTokens",
    step = "1"
  ) => (
    <input
      {...props}
      type="number"
      step={step}
      inputMode={step === "1" ? "numeric" : "decimal"}
      className={`${field} font-mono`}
      value={form[key]}
      onChange={(event) => update(key, event.target.value)}
    />
  );

  return (
    <form onSubmit={save} noValidate className="space-y-3">
      <Card title="Answers" subtitle="Used from the next message on. API calls can send their own values.">
        <div className="space-y-4">
          <fieldset>
            <legend className="mb-1.5 text-[12px] font-medium text-fg/90">Response language</legend>
            <div className="grid gap-2 sm:grid-cols-2">
              {languages.map((option) => (
                <label key={option.value} className={choice}>
                  <input
                    type="radio"
                    name="responseLanguage"
                    className="mt-0.5 h-3.5 w-3.5 shrink-0 accent-accent"
                    checked={form.responseLanguage === option.value}
                    onChange={() => update("responseLanguage", option.value)}
                  />
                  <ChoiceText label={option.label} hint={option.hint} />
                </label>
              ))}
            </div>
          </fieldset>

          <div className="grid gap-4 sm:grid-cols-2">
            <FormField
              label="Temperature"
              hint="0 to 2. Low gives steady answers, high gives more varied ones."
              error={errors.temperature}
            >
              {(props) => numberInput(props, "temperature", "0.05")}
            </FormField>
            <FormField
              label="Max tokens"
              hint="The longest answer allowed. Must be below the context size."
              error={errors.maxTokens}
            >
              {(props) => numberInput(props, "maxTokens")}
            </FormField>
          </div>

          <FormField
            label="System prompt"
            hint={`Instructions the model reads before every chat. ${form.systemPrompt.length} of ${SYSTEM_PROMPT_MAX} characters.`}
            error={errors.systemPrompt}
          >
            {(props) => (
              <textarea
                {...props}
                className={`${field} h-28 resize-y`}
                value={form.systemPrompt}
                onChange={(event) => update("systemPrompt", event.target.value)}
              />
            )}
          </FormField>

          <label className={choice}>
            <input
              type="checkbox"
              className="mt-0.5 h-3.5 w-3.5 shrink-0 accent-accent"
              checked={form.enableThinking}
              onChange={(event) => update("enableThinking", event.target.checked)}
            />
            <ChoiceText
              label="Think before answering"
              hint="For models that support it. Better on hard questions, but slower."
            />
          </label>
        </div>
      </Card>

      <Card
        title="Model server"
        subtitle="These three only take effect when the model is loaded again."
        action={<Badge tone="warn">Needs a reload</Badge>}
      >
        <div className="grid gap-4 sm:grid-cols-3">
          <FormField
            label="Context size"
            hint="How many tokens the model can keep in mind, 256 to 131072. More needs more memory."
            error={errors.contextSize}
          >
            {(props) => numberInput(props, "contextSize")}
          </FormField>
          <FormField
            label="GPU layers"
            hint="Parts of the model that run on the GPU. 0 is CPU only, 99 is everything. Has no effect in Docker, which uses the CPU."
            error={errors.gpuLayers}
          >
            {(props) => numberInput(props, "gpuLayers")}
          </FormField>
          <FormField
            label="CPU threads"
            hint="1 to 256. Use the number of physical cores, usually half of what Windows shows. More can make answers many times slower."
            error={errors.threads}
          >
            {(props) => numberInput(props, "threads")}
          </FormField>
        </div>
      </Card>

      {pendingReload > 0 && <ReloadCard key={pendingReload} onDone={() => setPendingReload(0)} />}
      <Messages error={error} notice={notice} />

      <div className="flex flex-wrap items-center justify-end gap-3">
        <p className="text-[12px] text-muted">{dirty ? "You have unsaved changes." : "All changes are saved."}</p>
        {dirty && (
          <button
            type="button"
            className={btn.ghost}
            disabled={busy}
            onClick={() => {
              setForm(savedForm);
              setError(null);
            }}
          >
            Undo changes
          </button>
        )}
        <button type="submit" className={btn.primary} disabled={busy || !dirty}>
          {busy ? <Spinner /> : <Icon name="check" className="h-3.5 w-3.5" />} Save settings
        </button>
      </div>
    </form>
  );
}

const choice =
  "flex cursor-pointer items-start gap-3 rounded-lg border border-line bg-base/40 p-3 transition-colors hover:border-line-strong has-checked:border-accent/50 has-checked:bg-accent/[0.05]";

function ChoiceText({ label, hint }: { label: string; hint: string }) {
  return (
    <span className="min-w-0">
      <span className="block text-[12.5px] font-medium text-fg">{label}</span>
      <span className="mt-0.5 block text-[12px] leading-relaxed text-muted">{hint}</span>
    </span>
  );
}

/** Offered after a setting was saved that the running model does not use yet. */
function ReloadCard({ onDone }: { onDone: () => void }) {
  const { status, phase, busy, modelId, modelName, actionError, load } = useInference();
  const [started, setStarted] = useState(false);

  const done = started && !busy && phase === "ready";
  const failed = started && !busy && phase === "failed";
  const running = phase === "ready" || busy;

  function message(): string {
    if (done) return `${modelName} was loaded again and uses the new settings.`;
    if (failed) return `The model could not be loaded: ${status?.lastError}`;
    if (busy) return `Loading ${modelName ?? "the model"} with the new settings…`;
    if (phase === "unknown") return "Checking the model…";
    return running
      ? `${modelName} still runs with the old model server settings. Reloading stops answers that are being written.`
      : "No model is loaded. The new settings are used the next time you load one.";
  }

  return (
    <div className="space-y-3 rounded-card border border-warn/35 bg-warn/[0.06] p-4">
      <div className="flex flex-wrap items-center justify-between gap-3">
        <p role="status" className="min-w-0 flex-1 basis-60 text-[12.5px] leading-relaxed text-fg">
          {message()}
        </p>
        <div className="flex items-center gap-2">
          {busy && <PhaseBadge phase={phase} />}
          {!done && !busy && running && modelId && (
            <button
              type="button"
              className={btn.primary}
              onClick={() => {
                setStarted(true);
                void load({ id: modelId, name: modelName ?? "the model" });
              }}
            >
              <Icon name="refresh" className="h-3.5 w-3.5" />
              Reload model
            </button>
          )}
          {failed && (
            <Link href="/models" className={btn.primary}>
              Open Models
            </Link>
          )}
          {!busy && (
            <button type="button" className={btn.ghost} onClick={onDone}>
              {done || !running ? "Close" : "Later"}
            </button>
          )}
        </div>
      </div>
      <Messages error={failed ? null : actionError} />
    </div>
  );
}

function PasswordCard() {
  const [current, setCurrent] = useState("");
  const [next, setNext] = useState("");
  const [repeat, setRepeat] = useState("");
  const [submitted, setSubmitted] = useState(false);
  const [busy, setBusy] = useState(false);
  const [notice, setNotice] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const lock = useRef(false);

  const problems = {
    current: current ? null : "Enter your current password.",
    next: next.length < 8 ? "Use at least 8 characters." : null,
    repeat: repeat === next ? null : "The two new passwords are not the same.",
  };

  async function submit(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (lock.current) return;
    setSubmitted(true);
    setError(null);
    setNotice(null);

    if (problems.current || problems.next || problems.repeat) {
      focusFirstError(event.currentTarget);
      return;
    }

    lock.current = true;
    setBusy(true);
    try {
      const result = await api<{ message: string }>("/api/auth/password", {
        method: "POST",
        json: { currentPassword: current, newPassword: next },
      });
      setNotice(result.message);
      setCurrent("");
      setNext("");
      setRepeat("");
      setSubmitted(false);
    } catch (err) {
      setError(errorText(err, "Could not change the password."));
    } finally {
      lock.current = false;
      setBusy(false);
    }
  }

  return (
    <Card title="Password" subtitle="Change the password you sign in with.">
      <form onSubmit={submit} noValidate className="space-y-3">
        <div className="grid gap-3 sm:grid-cols-3">
          <FormField label="Current password" error={submitted ? problems.current : null}>
            {(props) => (
              <input
                {...props}
                className={field}
                type="password"
                value={current}
                onChange={(event) => setCurrent(event.target.value)}
                autoComplete="current-password"
              />
            )}
          </FormField>
          <FormField label="New password" hint="At least 8 characters." error={submitted ? problems.next : null}>
            {(props) => (
              <input
                {...props}
                className={field}
                type="password"
                value={next}
                onChange={(event) => setNext(event.target.value)}
                autoComplete="new-password"
              />
            )}
          </FormField>
          <FormField label="Repeat new password" error={submitted ? problems.repeat : null}>
            {(props) => (
              <input
                {...props}
                className={field}
                type="password"
                value={repeat}
                onChange={(event) => setRepeat(event.target.value)}
                autoComplete="new-password"
              />
            )}
          </FormField>
        </div>

        <Messages error={error} notice={notice} />

        <button type="submit" className={btn.ghost} disabled={busy}>
          {busy ? <Spinner /> : <Icon name="keys" className="h-3.5 w-3.5" />} Change password
        </button>
      </form>
    </Card>
  );
}
