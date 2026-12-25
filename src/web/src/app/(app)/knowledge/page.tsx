"use client";

import { useRef, useState } from "react";
import { api, formatBytes, formatDate } from "@/lib/api";
import type { KnowledgeDocument } from "@/lib/types";
import { ConfirmDialog } from "@/components/admin/Dialog";
import { Loading, LoadFailed, Messages } from "@/components/admin/feedback";
import { FormField, field, focusFirstError } from "@/components/admin/FormField";
import { errorText, useRemote } from "@/components/admin/remote";
import {
  KNOWLEDGE_MAX_BYTES,
  KNOWLEDGE_TYPES,
  TITLE_MAX,
  knowledgeFileError,
} from "@/components/admin/validation";
import { Card, Empty, Icon, PageHeader, Spinner, btn, td, th } from "@/components/ui";

type Added = { title: string; chunkCount: number };

export default function KnowledgePage() {
  const { data: documents, error, refresh } = useRemote<KnowledgeDocument[]>(
    "/api/knowledge",
    "Could not load the documents."
  );
  const [notice, setNotice] = useState<string | null>(null);
  const [removing, setRemoving] = useState<KnowledgeDocument | null>(null);

  async function remove(doc: KnowledgeDocument) {
    await api(`/api/knowledge/${doc.id}`, { method: "DELETE" });
    setNotice(`Deleted ${doc.title}.`);
    await refresh();
  }

  return (
    <div className="space-y-5">
      <PageHeader
        eyebrow="context"
        title="Knowledge"
        description="Your own documents. When Knowledge is on in a chat, matching parts are given to the model."
      />

      <p className="flex items-start gap-2 rounded-lg border border-line bg-card px-3.5 py-2.5 text-[12.5px] leading-relaxed text-muted">
        <Icon name="search" className="mt-0.5 h-3.5 w-3.5 shrink-0" />
        <span>
          Search works on exact words, not on meaning. Ask with the same words your documents use.
        </span>
      </p>

      <Messages error={documents ? error : null} notice={notice} />

      <div className="grid gap-3 lg:grid-cols-2">
        <PasteCard onAdded={refresh} />
        <UploadCard onAdded={refresh} />
      </div>

      <Card
        title="Documents"
        subtitle={documents ? `${documents.length} stored` : undefined}
        bodyClassName={documents?.length ? "p-0" : "p-4"}
      >
        {!documents ? (
          error ? (
            <LoadFailed message={error} onRetry={refresh} />
          ) : (
            <Loading label="Loading documents…" />
          )
        ) : documents.length === 0 ? (
          <Empty title="No documents yet" hint="Upload a file or paste text above." />
        ) : (
          <table className="w-full">
            <thead>
              <tr>
                <th className={th}>Title</th>
                <th className={`${th} hidden lg:table-cell`}>File</th>
                <th className={`${th} hidden !text-right sm:table-cell`}>Parts</th>
                <th className={`${th} hidden !text-right sm:table-cell`}>Size</th>
                <th className={`${th} hidden md:table-cell`}>Added</th>
                <th className={`${th} !text-right`}>
                  <span className="sr-only">Actions</span>
                </th>
              </tr>
            </thead>
            <tbody>
              {documents.map((doc) => (
                <tr key={doc.id} className="transition-colors hover:bg-raised/30">
                  <td className={`${td} font-medium text-fg [overflow-wrap:anywhere]`}>
                    {doc.title}
                    <span className="mt-0.5 block text-[11.5px] font-normal text-muted sm:hidden">
                      {formatBytes(doc.sizeBytes)} · {doc.chunkCount} parts
                    </span>
                    <span className="block text-[11.5px] font-normal text-muted md:hidden">
                      {formatDate(doc.createdAt)}
                    </span>
                  </td>
                  <td
                    className={`${td} hidden font-mono text-[11.5px] text-muted [overflow-wrap:anywhere] lg:table-cell`}
                  >
                    {doc.fileName}
                  </td>
                  <td className={`${td} hidden text-right font-mono text-[11.5px] text-muted sm:table-cell`}>
                    {doc.chunkCount.toLocaleString()}
                  </td>
                  <td
                    className={`${td} hidden whitespace-nowrap text-right font-mono text-[11.5px] text-muted sm:table-cell`}
                  >
                    {formatBytes(doc.sizeBytes)}
                  </td>
                  <td className={`${td} hidden whitespace-nowrap text-[12px] text-muted md:table-cell`}>
                    {formatDate(doc.createdAt)}
                  </td>
                  <td className={`${td} text-right`}>
                    <button
                      type="button"
                      className={btn.danger}
                      aria-label={`Delete ${doc.title}`}
                      onClick={() => setRemoving(doc)}
                    >
                      Delete
                    </button>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        )}
      </Card>

      {removing && (
        <ConfirmDialog
          title="Delete this document?"
          confirmLabel="Delete"
          onConfirm={() => remove(removing)}
          onClose={() => setRemoving(null)}
        >
          <p className="[overflow-wrap:anywhere]">
            <span className="font-medium text-fg">{removing.title}</span> will no longer be used in chats. It
            cannot be undone.
          </p>
        </ConfirmDialog>
      )}
    </div>
  );
}

function PasteCard({ onAdded }: { onAdded: () => Promise<unknown> }) {
  const [title, setTitle] = useState("");
  const [text, setText] = useState("");
  const [submitted, setSubmitted] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const lock = useRef(false);

  const titleProblem =
    title.trim().length > TITLE_MAX
      ? `Use at most ${TITLE_MAX} characters. Now ${title.trim().length}.`
      : null;

  async function add(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (lock.current) return;
    setSubmitted(true);
    setError(null);
    setNotice(null);

    if (titleProblem || !text.trim()) {
      focusFirstError(event.currentTarget);
      return;
    }
    if (new Blob([text]).size > KNOWLEDGE_MAX_BYTES) {
      setError("The text is larger than 8 MB. Split it into smaller documents.");
      return;
    }

    lock.current = true;
    setBusy(true);
    try {
      const added = await api<Added>("/api/knowledge/text", {
        method: "POST",
        json: { title: title.trim() || "Pasted note", content: text },
      });
      setNotice(`Added ${added.title}.`);
      setTitle("");
      setText("");
      setSubmitted(false);
      await onAdded();
    } catch (err) {
      setError(errorText(err, "Could not add the text."));
    } finally {
      lock.current = false;
      setBusy(false);
    }
  }

  return (
    <Card title="Paste text" subtitle="Notes, plain text or Markdown">
      <form onSubmit={add} noValidate className="space-y-3">
        <FormField label="Title" hint="Optional. Empty gives “Pasted note”." error={titleProblem}>
          {(props) => (
            <input
              {...props}
              className={field}
              value={title}
              onChange={(event) => setTitle(event.target.value)}
              autoComplete="off"
            />
          )}
        </FormField>
        <FormField
          label="Text"
          hint={`${text.length.toLocaleString()} characters`}
          error={submitted && !text.trim() ? "Paste or type some text." : null}
        >
          {(props) => (
            <textarea
              {...props}
              className={`${field} h-40 resize-y`}
              placeholder="Paste a guide, a price list or an article…"
              value={text}
              onChange={(event) => setText(event.target.value)}
            />
          )}
        </FormField>
        <Messages error={error} notice={notice} />
        <button type="submit" className={btn.primary} disabled={busy}>
          {busy ? <Spinner /> : <Icon name="plus" className="h-3.5 w-3.5" />}
          Add text
        </button>
      </form>
    </Card>
  );
}

type UploadItem = { name: string; state: "waiting" | "sending" | "done" | "failed"; detail: string };

/** Text has no zero bytes, except UTF-16, which starts with a byte order mark the API understands. */
async function looksBinary(file: File): Promise<boolean> {
  const head = new Uint8Array(await file.slice(0, 8192).arrayBuffer());
  const utf16 = (head[0] === 0xff && head[1] === 0xfe) || (head[0] === 0xfe && head[1] === 0xff);
  return !utf16 && head.includes(0);
}

async function sendFile(file: File): Promise<string> {
  const problem = knowledgeFileError(file.name, file.size);
  if (problem) throw new Error(problem);
  if (await looksBinary(file)) throw new Error("This does not look like plain text.");

  const form = new FormData();
  form.append("file", file);
  const added = await api<Added>("/api/knowledge/upload", { method: "POST", body: form });
  return `Added, ${added.chunkCount} ${added.chunkCount === 1 ? "part" : "parts"}`;
}

function UploadCard({ onAdded }: { onAdded: () => Promise<unknown> }) {
  const [items, setItems] = useState<UploadItem[]>([]);
  const [busy, setBusy] = useState(false);
  const [dragging, setDragging] = useState(false);
  const fileRef = useRef<HTMLInputElement>(null);
  const lock = useRef(false);

  async function upload(files: File[]) {
    if (lock.current || files.length === 0) return;
    lock.current = true;
    setBusy(true);
    setItems(files.map((file) => ({ name: file.name, state: "waiting", detail: "Waiting" })));

    const update = (index: number, change: Partial<UploadItem>) =>
      setItems((current) => current.map((item, i) => (i === index ? { ...item, ...change } : item)));

    for (const [index, file] of files.entries()) {
      update(index, { state: "sending", detail: "Uploading" });
      try {
        update(index, { state: "done", detail: await sendFile(file) });
      } catch (err) {
        update(index, { state: "failed", detail: errorText(err, "Upload failed.") });
      }
    }

    await onAdded();
    lock.current = false;
    setBusy(false);
  }

  const done = items.filter((item) => item.state === "done").length;
  const failed = items.filter((item) => item.state === "failed").length;

  return (
    <Card title="Upload files" subtitle="Plain text, up to 8 MB per file">
      <button
        type="button"
        // Not `disabled`: a disabled button ignores drops, and the browser would open the file instead.
        aria-disabled={busy}
        className={`flex w-full flex-col items-center justify-center gap-2 rounded-lg border border-dashed px-4 text-center transition-colors aria-disabled:cursor-not-allowed ${
          items.length ? "py-6" : "min-h-[15.5rem] py-10"
        } ${
          dragging
            ? "border-accent/60 bg-accent/[0.06]"
            : "border-line-strong hover:border-accent/40 hover:bg-raised/40"
        }`}
        onClick={() => {
          if (!busy) fileRef.current?.click();
        }}
        onDragOver={(event) => {
          event.preventDefault();
          setDragging(true);
        }}
        onDragLeave={() => setDragging(false)}
        onDrop={(event) => {
          event.preventDefault();
          setDragging(false);
          void upload(Array.from(event.dataTransfer.files));
        }}
      >
        {busy ? (
          <Spinner className="h-5 w-5 text-accent" />
        ) : (
          <span className="grid h-9 w-9 place-items-center rounded-lg border border-line bg-raised text-muted">
            <Icon name="upload" className="h-4 w-4" />
          </span>
        )}
        <span className="text-[13px] font-medium text-fg">
          {busy ? "Uploading…" : "Choose files or drop them here"}
        </span>
        <span className="font-mono text-[11.5px] text-muted">{KNOWLEDGE_TYPES.join(" ")}</span>
      </button>
      <input
        ref={fileRef}
        type="file"
        multiple
        accept={KNOWLEDGE_TYPES.join(",")}
        className="hidden"
        onChange={(event) => {
          void upload(Array.from(event.target.files ?? []));
          event.target.value = "";
        }}
      />

      <p role="status" className={items.length ? "mt-3 text-[12px] text-fg" : "sr-only"}>
        {items.length > 0 &&
          `${done} of ${items.length} added${failed ? `, ${failed} failed` : ""}${busy ? "…" : "."}`}
      </p>
      {items.length > 0 && (
        <ul className="mt-2 max-h-56 space-y-1.5 overflow-y-auto">
          {items.map((item, index) => (
            <li key={index} className="flex items-start gap-2 text-[12px]">
              {item.state === "sending" ? (
                <Spinner className="mt-0.5 h-3.5 w-3.5 shrink-0 text-muted" />
              ) : (
                <Icon
                  name={item.state === "done" ? "check" : item.state === "failed" ? "warning" : "file"}
                  className={`mt-0.5 h-3.5 w-3.5 shrink-0 ${
                    item.state === "done" ? "text-accent" : item.state === "failed" ? "text-danger" : "text-muted"
                  }`}
                />
              )}
              <span className="min-w-0 [overflow-wrap:anywhere]">
                <span className="text-fg">{item.name}</span>{" "}
                <span className={item.state === "failed" ? "text-danger" : "text-muted"}>{item.detail}</span>
              </span>
            </li>
          ))}
        </ul>
      )}
    </Card>
  );
}
