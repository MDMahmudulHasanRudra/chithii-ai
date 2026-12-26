"use client";

import { useEffect, useRef, useState } from "react";
import { api, formatBytes } from "@/lib/api";
import type { HubFile, HubReply, HubRepo, ModelDownload } from "@/lib/types";
import { Messages } from "@/components/admin/feedback";
import { field } from "@/components/admin/FormField";
import { errorText, useRemote } from "@/components/admin/remote";
import { Badge, Card, Icon, Spinner, btn } from "@/components/ui";

/** Small models that run well without a graphics card. */
const suggestions = ["google/gemma-4-E2B-it-qat-q4_0-gguf", "unsloth/Qwen3.5-2B-GGUF", "unsloth/Qwen3-0.6B-GGUF"];

const FILES_SHOWN = 4;

type DownloadReply = { download: ModelDownload | null };

/** Finds a model on Hugging Face by its name and downloads it on the server. */
export function HubPanel({
  totalMemoryBytes,
  onInstalled,
}: {
  totalMemoryBytes: number | null;
  onInstalled: (modelId: string | null) => void;
}) {
  const [text, setText] = useState("");
  const [reply, setReply] = useState<HubReply | null>(null);
  const [searching, setSearching] = useState(false);
  const [starting, setStarting] = useState<string | null>(null);
  const [showAll, setShowAll] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [dismissed, setDismissed] = useState(false);
  const search = useRef<AbortController | null>(null);

  const { data, refresh } = useRemote<DownloadReply>(
    "/api/models/download",
    "Could not read the download.",
    (latest) => (latest?.download?.active ? 1_500 : 15_000)
  );
  const download = data?.download ?? null;
  const active = download?.active ?? false;

  // Tell the page once when a download that was seen running has ended.
  const wasActive = useRef(false);
  const installed = useRef(onInstalled);
  useEffect(() => {
    installed.current = onInstalled;
  });
  const state = download?.state;
  const modelId = download?.modelId ?? null;
  useEffect(() => {
    if (state === "loading" || (wasActive.current && !active && modelId)) installed.current(modelId);
    wasActive.current = active;
  }, [state, active, modelId]);

  useEffect(() => () => search.current?.abort(), []);

  async function find(query: string) {
    const words = query.trim();
    if (!words) return;
    search.current?.abort();
    const request = new AbortController();
    search.current = request;

    setText(words);
    setSearching(true);
    setError(null);
    setShowAll(false);
    try {
      const found = await api<HubReply>(`/api/models/hub?q=${encodeURIComponent(words)}`, { signal: request.signal });
      if (!request.signal.aborted) setReply(found);
    } catch (err) {
      if (request.signal.aborted) return;
      setReply(null);
      setError(errorText(err, "Could not search Hugging Face."));
    } finally {
      if (!request.signal.aborted) setSearching(false);
    }
  }

  async function start(repo: string, file: HubFile) {
    if (starting) return;
    setStarting(file.file);
    setError(null);
    try {
      await api("/api/models/download", { method: "POST", json: { repo, file: file.file, load: true } });
      setDismissed(false);
      setReply(null);
      setText("");
      await refresh();
    } catch (err) {
      setError(errorText(err, "Could not start the download."));
    } finally {
      setStarting(null);
    }
  }

  async function cancel() {
    try {
      await api("/api/models/download", { method: "DELETE" });
    } catch (err) {
      setError(errorText(err, "Could not cancel the download."));
    }
    await refresh();
  }

  async function resume(last: ModelDownload) {
    setError(null);
    try {
      await api("/api/models/download", { method: "POST", json: { repo: last.repo, file: last.file, load: true } });
    } catch (err) {
      setError(errorText(err, "Could not start the download."));
    }
    await refresh();
  }

  const files = reply?.files ?? [];
  const shown = showAll ? files : pick(files);

  return (
    <Card
      title="Add a model from Hugging Face"
      subtitle="Type its name. The server downloads it and starts it, so you can close this page."
    >
      <div className="flex flex-col gap-3">
        {download && (active || !dismissed) && download.state !== "cancelled" && (
          <DownloadProgress
            download={download}
            onCancel={cancel}
            onResume={() => resume(download)}
            onClose={() => setDismissed(true)}
          />
        )}

        {!active && (
          <>
            <form
              role="search"
              className="flex flex-col gap-2 sm:flex-row"
              onSubmit={(event) => {
                event.preventDefault();
                void find(text);
              }}
            >
              <input
                type="text"
                aria-label="Model name or address on Hugging Face"
                placeholder="Qwen/Qwen3.5-4B"
                className={`${field} font-mono`}
                autoCapitalize="none"
                autoComplete="off"
                spellCheck={false}
                maxLength={300}
                value={text}
                onChange={(event) => setText(event.target.value)}
              />
              <button type="submit" className={`${btn.primary} shrink-0`} disabled={searching || !text.trim()}>
                {searching ? <Spinner /> : <Icon name="search" className="h-3.5 w-3.5" />}
                Find
              </button>
            </form>

            {!reply && (
              <div className="flex flex-wrap items-center gap-1.5">
                <span className="mr-1 text-[12px] text-muted">Good without a graphics card:</span>
                {suggestions.map((repo) => (
                  <button key={repo} type="button" className={chip} disabled={searching} onClick={() => void find(repo)}>
                    {shortName(repo)}
                  </button>
                ))}
              </div>
            )}
          </>
        )}

        <Messages error={error} />

        <div role="status" className="empty:sr-only">
          {!active && reply && files.length === 0 && reply.repos.length === 0 && (
            <p className="py-4 text-center text-[13px] text-muted">
              Nothing found. Check the spelling, or try fewer words.
            </p>
          )}
        </div>

        {!active && reply && files.length > 0 && (
          <div>
            <p className="mb-1.5 text-[12px] text-muted">
              Versions of <span className="font-mono text-fg">{reply.repo}</span>. A larger file answers better but
              slower.
            </p>
            <ul className={list}>
              {shown.map((file) => (
                <FileRow
                  key={file.file}
                  file={file}
                  tooLarge={totalMemoryBytes !== null && file.sizeBytes * 1.2 > totalMemoryBytes}
                  busy={starting !== null}
                  starting={starting === file.file}
                  onDownload={() => void start(reply.repo!, file)}
                />
              ))}
            </ul>
            {files.length > shown.length && (
              <button type="button" className={`${btn.subtle} mt-1.5`} onClick={() => setShowAll(true)}>
                Show all {files.length} versions
              </button>
            )}
          </div>
        )}

        {!active && reply && reply.repos.length > 0 && (
          <div>
            <p className="mb-1.5 text-[12px] text-muted">
              {reply.repo ? (
                <>
                  <span className="font-mono text-fg">{reply.repo}</span> has no GGUF files. These uploads of it do.
                </>
              ) : (
                "Choose a model."
              )}
            </p>
            <ul className={list}>
              {reply.repos.map((repo) => (
                <RepoRow key={repo.id} repo={repo} disabled={searching} onChoose={() => void find(repo.id)} />
              ))}
            </ul>
          </div>
        )}
      </div>
    </Card>
  );
}

const list = "divide-y divide-line/60 overflow-hidden rounded-lg border border-line";
const chip =
  "rounded-md border border-line bg-raised/50 px-2 py-1 font-mono text-[11.5px] text-muted transition-colors hover:border-line-strong hover:text-fg disabled:opacity-40 pointer-coarse:min-h-10 pointer-coarse:px-3";

/** The recommended version and the ones next to it in size. */
function pick(files: HubFile[]): HubFile[] {
  if (files.length <= FILES_SHOWN) return files;
  const best = Math.max(0, files.findIndex((file) => file.recommended));
  const first = Math.min(Math.max(0, best - 1), files.length - FILES_SHOWN);
  return files.slice(first, first + FILES_SHOWN);
}

function shortName(repo: string): string {
  return repo.split("/")[1].replace(/(-qat-q4_0)?-GGUF$/i, "");
}

function FileRow({
  file,
  tooLarge,
  busy,
  starting,
  onDownload,
}: {
  file: HubFile;
  tooLarge: boolean;
  busy: boolean;
  starting: boolean;
  onDownload: () => void;
}) {
  return (
    <li className="flex items-center gap-3 px-3 py-2.5">
      <div className="min-w-0 flex-1">
        <p className="text-[13px] font-medium text-fg [overflow-wrap:anywhere]">{file.name}</p>
        <p className="mt-0.5 flex flex-wrap items-center gap-x-2 gap-y-1 text-[11.5px] text-muted">
          <span className="font-mono">{formatBytes(file.sizeBytes)}</span>
          {file.recommended && <span className="text-accent">Recommended for this server</span>}
          {tooLarge && <span className="text-danger">Too large for the memory of this server</span>}
        </p>
      </div>
      {file.installed ? (
        <Badge tone="good">On the server</Badge>
      ) : (
        <button
          type="button"
          className={`${file.recommended ? btn.primary : btn.ghost} shrink-0`}
          aria-label={`Download ${file.name}`}
          disabled={busy || tooLarge}
          onClick={onDownload}
        >
          {starting ? <Spinner /> : <Icon name="down" className="h-3.5 w-3.5" />}
          Download
        </button>
      )}
    </li>
  );
}

function RepoRow({ repo, disabled, onChoose }: { repo: HubRepo; disabled: boolean; onChoose: () => void }) {
  return (
    <li>
      <button
        type="button"
        disabled={disabled}
        onClick={onChoose}
        className="flex w-full items-center gap-3 px-3 py-2.5 text-left transition-colors hover:bg-raised/40 disabled:opacity-60 pointer-coarse:min-h-11"
      >
        <span className="min-w-0 flex-1 font-mono text-[12.5px] text-fg [overflow-wrap:anywhere]">{repo.id}</span>
        {repo.needsPermission && <Badge tone="warn">Needs permission</Badge>}
        <span className="hidden shrink-0 text-right font-mono text-[11.5px] text-muted sm:block">
          {repo.downloads.toLocaleString("en")} downloads
        </span>
        <Icon name="chevron" className="h-3.5 w-3.5 shrink-0 text-muted" />
      </button>
    </li>
  );
}

function DownloadProgress({
  download,
  onCancel,
  onResume,
  onClose,
}: {
  download: ModelDownload;
  onCancel: () => Promise<void>;
  onResume: () => Promise<void>;
  onClose: () => void;
}) {
  const [busy, setBusy] = useState(false);
  const { state, active, receivedBytes, totalBytes, bytesPerSecond } = download;
  const percent = totalBytes ? Math.min(100, Math.floor((receivedBytes / totalBytes) * 100)) : 0;
  const name = download.file.split("/").pop()!.replace(/\.gguf$/i, "");

  async function run(action: () => Promise<void>) {
    if (busy) return;
    setBusy(true);
    await action();
    setBusy(false);
  }

  if (!active) {
    return (
      <div className="space-y-2.5">
        <Messages
          error={state === "failed" ? `${name}: ${download.error}` : null}
          notice={state === "done" ? `${name} is on the server and answers now.` : null}
        />
        <div className="flex gap-2">
          {state === "failed" && !download.modelId && (
            <button type="button" className={btn.ghost} disabled={busy} onClick={() => void run(onResume)}>
              {busy ? <Spinner /> : <Icon name="refresh" className="h-3.5 w-3.5" />} Try again
            </button>
          )}
          <button type="button" className={btn.ghost} onClick={onClose}>
            Close
          </button>
        </div>
      </div>
    );
  }

  const step = {
    downloading: bytesPerSecond
      ? `${formatBytes(bytesPerSecond)}/s, about ${duration((totalBytes - receivedBytes) / bytesPerSecond)} left`
      : "Connecting to Hugging Face…",
    checking: "Checking the file…",
    loading: "Downloaded. Starting the model…",
  }[state as "downloading" | "checking" | "loading"];

  return (
    <div className="space-y-2.5">
      <div className="flex flex-wrap items-baseline justify-between gap-x-3 gap-y-1 text-[12.5px]">
        <span className="min-w-0 font-medium text-fg [overflow-wrap:anywhere]">{name}</span>
        <span className="font-mono text-[12px] text-muted">
          {formatBytes(receivedBytes)} of {formatBytes(totalBytes)} · {percent}%
        </span>
      </div>
      <div
        className="h-1.5 overflow-hidden rounded-full bg-raised"
        role="progressbar"
        aria-valuenow={percent}
        aria-valuemin={0}
        aria-valuemax={100}
        aria-label={`Download of ${name}`}
      >
        <div className="h-full rounded-full bg-accent transition-[width] duration-500" style={{ width: `${percent}%` }} />
      </div>
      <div className="flex flex-wrap items-center justify-between gap-2">
        <p className="text-[12px] text-muted">{step}</p>
        <button type="button" className={btn.ghost} disabled={busy} onClick={() => void run(onCancel)}>
          {busy && <Spinner />} Cancel
        </button>
      </div>
    </div>
  );
}

function duration(seconds: number): string {
  if (seconds < 60) return `${Math.max(1, Math.round(seconds))} s`;
  const minutes = Math.round(seconds / 60);
  return minutes < 60 ? `${minutes} min` : `${Math.floor(minutes / 60)} h ${minutes % 60} min`;
}
