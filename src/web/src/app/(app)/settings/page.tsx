"use client";

import Link from "next/link";
import { useRef, useState } from "react";
import { api, formatBytes } from "@/lib/api";
import type { AppSettings, Model } from "@/lib/types";
import { Loading, LoadFailed, Messages, PhaseBadge } from "@/components/admin/feedback";
import { FormField, field, focusFirstError, type ControlProps } from "@/components/admin/FormField";
import { errorText, useRemote } from "@/components/admin/remote";
import { useInference } from "@/components/admin/useInference";
import { useLeaveGuard } from "@/components/admin/useLeaveGuard";
import { SYSTEM_PROMPT_MAX, readForm, toForm, type SettingsForm } from "@/components/admin/validation";
import { Card, Icon, PageHeader, Spinner, btn } from "@/components/ui";

const loadOnly = ["contextSize", "gpuLayers", "threads"] as const;

type Choice = { value: string; label: string; hint: string };

const languages: Choice[] = [
  { value: "en", label: "English first", hint: "English, unless you ask for another language." },
  { value: "auto", label: "Same as the question", hint: "A question in Bangla gets an answer in Bangla." },
];

const lengths: Choice[] = [
  { value: "512", label: "Short", hint: "Fastest" },
  { value: "1024", label: "Normal", hint: "About one page" },
  { value: "2048", label: "Long", hint: "Takes longer" },
];

const styles: Choice[] = [
  { value: "0.2", label: "Exact", hint: "Steady, for facts" },
  { value: "0.7", label: "Balanced", hint: "Good for most work" },
  { value: "1", label: "Creative", hint: "More variety" },
];

export default function SettingsPage() {
  const { data, error, refresh } = useRemote<AppSettings>("/api/settings", "Could not load the settings.");

  return (
    <div className="space-y-5">
      <PageHeader
        eyebrow="configuration"
        title="Settings"
        description="Choose a model and how it answers. The normal choices suit most work."
      />

      <ModelCard />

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
  const advanced = useRef<HTMLDetailsElement>(null);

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
      if (advanced.current && Object.keys(errors).some((key) => key !== "systemPrompt")) advanced.current.open = true;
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
      <Card title="Answers" subtitle="Used from the next message on.">
        <div className="space-y-5">
          <Choices
            legend="Language"
            name="responseLanguage"
            columns="sm:grid-cols-2"
            options={languages}
            value={form.responseLanguage}
            onChange={(value) => update("responseLanguage", value as SettingsForm["responseLanguage"])}
          />
          <Choices
            legend="Length"
            name="length"
            options={lengths}
            value={form.maxTokens}
            custom={`${form.maxTokens} tokens`}
            onChange={(value) => update("maxTokens", value)}
          />
          <Choices
            legend="Style"
            name="style"
            options={styles}
            value={form.temperature}
            custom={`temperature ${form.temperature}`}
            onChange={(value) => update("temperature", value)}
          />

          <FormField
            label="Your instructions"
            hint={`The model reads this before every chat, for example your business and your tone. ${form.systemPrompt.length} of ${SYSTEM_PROMPT_MAX} characters.`}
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
        </div>
      </Card>

      <details
        ref={advanced}
        className="group rounded-card border border-line bg-card"
      >
        <summary className="flex cursor-pointer list-none items-center gap-3 px-4 py-3 [&::-webkit-details-marker]:hidden">
          <Icon name="chevron" className="h-3.5 w-3.5 shrink-0 text-muted transition-transform group-open:rotate-90" />
          <span className="min-w-0">
            <span className="block text-[13px] font-semibold text-fg">Advanced</span>
            <span className="mt-0.5 block text-[11.5px] text-muted">Exact numbers. You do not need to change these.</span>
          </span>
        </summary>
        <div className="space-y-5 border-t border-line p-4">
          <label className={choice}>
            <input
              type="checkbox"
              className="mt-0.5 h-3.5 w-3.5 shrink-0 accent-accent"
              checked={form.enableThinking}
              onChange={(event) => update("enableThinking", event.target.checked)}
            />
            <ChoiceText
              label="Think before answering"
              hint="Better on hard questions, but much slower. Only for models that support it."
            />
          </label>
          <div className="grid gap-4 sm:grid-cols-2">
            <FormField label="Max tokens" hint="The longest answer. Must be below the context size." error={errors.maxTokens}>
              {(props) => numberInput(props, "maxTokens")}
            </FormField>
            <FormField label="Temperature" hint="0 to 2. Lower is steadier." error={errors.temperature}>
              {(props) => numberInput(props, "temperature", "0.05")}
            </FormField>
          </div>
          <div className="grid gap-4 border-t border-line/60 pt-4 sm:grid-cols-3">
            <FormField
              label="Context size"
              hint="Tokens the model can keep in mind. More needs more memory."
              error={errors.contextSize}
            >
              {(props) => numberInput(props, "contextSize")}
            </FormField>
            <FormField label="CPU threads" hint="0 is automatic, the fastest for most servers." error={errors.threads}>
              {(props) => numberInput(props, "threads")}
            </FormField>
            <FormField label="GPU layers" hint="Only for a graphics card. Ignored without one." error={errors.gpuLayers}>
              {(props) => numberInput(props, "gpuLayers")}
            </FormField>
          </div>
          <p className="text-[11.5px] text-muted">The last three are used when the model starts again.</p>
        </div>
      </details>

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

/** A small set of choices. A value set under Advanced that matches none of them is shown as it is. */
function Choices({
  legend,
  name,
  options,
  value,
  custom,
  columns = "grid-cols-3",
  onChange,
}: {
  legend: string;
  name: string;
  options: Choice[];
  value: string;
  custom?: string;
  columns?: string;
  onChange: (value: string) => void;
}) {
  const known = options.some((option) => Number(option.value) === Number(value) || option.value === value);
  return (
    <fieldset>
      <legend className="mb-1.5 text-[12px] font-medium text-fg/90">
        {legend}
        {!known && custom && <span className="ml-2 font-normal text-muted">Set under Advanced: {custom}</span>}
      </legend>
      <div className={`grid gap-2 ${columns}`}>
        {options.map((option) => (
          <label key={option.value} className={choice}>
            <input
              type="radio"
              name={name}
              className="mt-0.5 h-3.5 w-3.5 shrink-0 accent-accent"
              checked={option.value === value || (value.trim() !== "" && Number(option.value) === Number(value))}
              onChange={() => onChange(option.value)}
            />
            <ChoiceText label={option.label} hint={option.hint} />
          </label>
        ))}
      </div>
    </fieldset>
  );
}

/** Picks the model that answers, from the ones on the server. */
function ModelCard() {
  const { data, error, refresh } = useRemote<Model[]>("/api/models", "Could not load the model list.", 30_000);
  const { phase, status, busy, modelId, actionError, load } = useInference();
  const [picked, setPicked] = useState<string | null>(null);

  const models = data?.filter((model) => model.isEnabled) ?? [];
  const running = phase === "ready" || phase === "loading" ? modelId : null;
  const value = picked ?? running ?? "";
  const choiceMade = models.find((model) => model.id === value);

  return (
    <Card
      title="Model"
      subtitle="Smaller models answer faster, larger ones answer better."
      action={<PhaseBadge phase={phase} />}
    >
      {!data ? (
        error ? (
          <LoadFailed message={error} onRetry={refresh} />
        ) : (
          <Loading label="Loading the model list…" />
        )
      ) : (
        <div className="flex flex-col gap-3">
          {models.length > 0 && (
            <div className="flex flex-col gap-2 sm:flex-row">
              <select
                aria-label="Model"
                className={field}
                value={value}
                disabled={busy}
                onChange={(event) => setPicked(event.target.value)}
              >
                {!choiceMade && <option value="">Choose a model</option>}
                {models.map((model) => (
                  <option key={model.id} value={model.id}>
                    {model.displayName} ({formatBytes(model.sizeBytes)})
                  </option>
                ))}
              </select>
              <button
                type="button"
                className={`${btn.primary} shrink-0`}
                disabled={busy || !choiceMade || choiceMade.id === running}
                onClick={async () => {
                  if (!choiceMade) return;
                  await load({ id: choiceMade.id, name: choiceMade.displayName });
                  setPicked(null);
                }}
              >
                {busy && <Spinner />}
                {choiceMade && choiceMade.id === running && !busy ? "In use" : "Use this model"}
              </button>
            </div>
          )}
          <p className="text-[12px] text-muted">
            {models.length === 0 ? "No model on the server yet. " : "Want another one? "}
            <Link href="/models" className="text-accent underline-offset-2 hover:underline">
              Add a model from Hugging Face
            </Link>
          </p>
          <Messages error={actionError ?? (phase === "failed" ? `The model could not be started: ${status?.lastError}` : null)} />
        </div>
      )}
    </Card>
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
      ? `${modelName} still runs with the old numbers. Reloading stops answers that are being written.`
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
